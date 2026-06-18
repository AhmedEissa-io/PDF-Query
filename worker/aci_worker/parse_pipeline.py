from __future__ import annotations

from collections import Counter
from dataclasses import dataclass, field
from datetime import datetime, timezone

from aci_worker.models import (
    ChunkRecord,
    ClauseRecord,
    DefinitionRecord,
    EquationRecord,
    EquationVariable,
    FigureRecord,
    PageLineRecord,
    PageInsightRecord,
    TableRecord,
    WorkerJobRequest,
)
from aci_worker.storage import ProjectPaths, append_jsonl, append_text, clear_file, read_manifest, write_manifest
from aci_worker.utils import (
    build_hierarchy,
    chunk_text,
    clean_text,
    classify_line_kind,
    detect_language,
    extract_clause_references,
    extract_variables,
    is_english_focused,
    keep_english_lines,
    looks_like_equation,
    make_bbox,
    make_confidence,
    markdown_table,
    parse_definition,
    parse_heading,
    progress,
)

try:
    import pytesseract
except ImportError:  # pragma: no cover
    pytesseract = None


@dataclass
class ClauseAccumulator:
    clause_id: str
    clause_number: str | None
    title: str | None
    page_start: int
    page_end: int
    chapter: str | None
    section: str | None
    subsection: str | None
    parent_id: str | None
    lines: list[str] = field(default_factory=list)
    ocr_scores: list[float] = field(default_factory=list)


@dataclass
class PageInsightAccumulator:
    page_number: int
    text_line_count: int = 0
    clause_count: int = 0
    definition_count: int = 0
    table_count: int = 0
    figure_count: int = 0
    equation_count: int = 0
    confidence_values: list[float] = field(default_factory=list)
    kinds_present: set[str] = field(default_factory=set)

    def note_text(self, line_count: int) -> None:
        self.text_line_count = line_count
        if line_count > 0:
            self.kinds_present.add("Text")

    def add_confidence(self, value: float) -> None:
        self.confidence_values.append(value)

    def to_record(self) -> PageInsightRecord:
        average_confidence = sum(self.confidence_values) / len(self.confidence_values) if self.confidence_values else 0.0
        text_component = min(1.0, self.text_line_count / 10.0)
        structure_count = self.clause_count + self.definition_count + self.table_count + self.figure_count + self.equation_count
        structure_component = min(1.0, (self.clause_count * 0.45) + ((structure_count - self.clause_count) * 0.16))
        confidence_component = average_confidence if self.confidence_values else (0.45 if self.text_line_count > 0 else 0.0)
        coverage_percent = round(
            min(1.0, (0.40 * confidence_component) + (0.25 * text_component) + (0.35 * structure_component)) * 100.0,
            1,
        )

        return PageInsightRecord(
            page_number=self.page_number,
            coverage_percent=coverage_percent,
            text_line_count=self.text_line_count,
            clause_count=self.clause_count,
            definition_count=self.definition_count,
            table_count=self.table_count,
            figure_count=self.figure_count,
            equation_count=self.equation_count,
            average_confidence=round(average_confidence, 3),
            kinds_present=sorted(self.kinds_present),
        )


def _resolve_requested_page_range(total_pages: int, job: WorkerJobRequest) -> tuple[int, int]:
    requested_start = job.parse_from_page or 1
    requested_end = job.parse_to_page or total_pages

    start_page = max(1, requested_start)
    end_page = min(total_pages, requested_end)
    if start_page > end_page:
        raise ValueError(f"Invalid parse page range: {start_page} to {end_page}.")

    return start_page, end_page


def run(job: WorkerJobRequest) -> None:
    if not job.pdf_path:
        raise ValueError("pdf_path is required for parse.")

    import fitz
    import pdfplumber

    paths = ProjectPaths(job.project_directory)
    paths.ensure()
    _reset_parse_outputs(paths)

    manifest = read_manifest(paths)
    manifest.pdf_path = job.pdf_path
    manifest.status = "parse"
    write_manifest(paths, manifest)

    with fitz.open(job.pdf_path) as document, pdfplumber.open(job.pdf_path) as plumber:
        counts = Counter()
        number_to_clause_id: dict[str, str] = {}
        used_clause_ids: set[str] = set()
        current_clause: ClauseAccumulator | None = None
        implicit_counter = 0
        chapter = section = subsection = None
        last_finalized_clause_id: str | None = None
        ocr_state = {"available": None}

        total_pages = len(document)
        parse_from_page, parse_to_page = _resolve_requested_page_range(total_pages, job)
        selected_page_numbers = list(range(parse_from_page, parse_to_page + 1))
        page_insights = {
            page_number: PageInsightAccumulator(page_number=page_number)
            for page_number in selected_page_numbers
        }
        manifest.pdf_page_count = total_pages
        progress(
            "parse",
            f"Opened PDF with {total_pages} pages. Parsing selected pages {parse_from_page} to {parse_to_page}.",
            0.01,
        )

        for selection_index, page_number in enumerate(selected_page_numbers, start=1):
            page = document.load_page(page_number - 1)
            progress(
                "parse",
                f"Parsing selected page {page_number} ({selection_index} of {len(selected_page_numbers)}).",
                selection_index / max(len(selected_page_numbers), 1),
            )
            page_text, ocr_confidence = _extract_page_text(page, job, ocr_state)
            raw_lines = [clean_text(line) for line in page_text.splitlines() if clean_text(line)]
            indexed_lines = [(index + 1, line) for index, line in enumerate(raw_lines)]
            active_lines = [
                (line_number, line)
                for line_number, line in indexed_lines
                if (not job.english_only) or is_english_focused(line)
            ]

            page_insights[page_number].note_text(len(active_lines))

            for line_number, line in indexed_lines:
                include_line = (not job.english_only) or is_english_focused(line)
                append_jsonl(
                    paths.json_path("line-items.jsonl"),
                    PageLineRecord(
                        id=f"LN_P{page_number:04d}_{line_number:04d}",
                        document_id=job.document_id,
                        page_number=page_number,
                        line_number=line_number,
                        raw_text=line,
                        cleaned_text=line,
                        language=detect_language(line),
                        line_kind=classify_line_kind(line),
                        confidence=ocr_confidence if include_line else max(0.2, ocr_confidence * 0.5),
                        source_clause_id=current_clause.clause_id if current_clause else None,
                    ),
                )
                counts["line_items"] += 1

            if not active_lines:
                continue

            if current_clause is None:
                implicit_counter += 1
                current_clause = ClauseAccumulator(
                    clause_id=_next_unique_clause_id(f"CL_P{page_number:04d}_{implicit_counter:03d}", used_clause_ids),
                    clause_number=None,
                    title=f"Page {page_number}",
                    page_start=page_number,
                    page_end=page_number,
                    chapter=chapter,
                    section=section,
                    subsection=subsection,
                    parent_id=None,
                )

            current_clause.page_end = page_number
            current_clause.ocr_scores.append(ocr_confidence)

            source_clause_id = current_clause.clause_id
            _extract_tables(plumber.pages[page_number - 1], page_number, job, paths, source_clause_id, counts, page_insights)
            _extract_figures(document, page, page_number, job, paths, source_clause_id, counts, [line for _, line in active_lines], page_insights)

            for line_number, line in active_lines:
                heading_number, heading_title = parse_heading(line)
                if heading_number:
                    if current_clause and current_clause.lines:
                        record = _flush_clause(current_clause, job, paths, counts)
                        _record_clause_insights(record, page_insights)
                        last_finalized_clause_id = record.id
                        if record.clause_number:
                            number_to_clause_id[record.clause_number] = record.id
                    chapter, section, subsection = _update_hierarchy(heading_number, chapter, section, subsection)
                    parent_id = _resolve_parent_id(heading_number, number_to_clause_id)
                    current_clause = ClauseAccumulator(
                        clause_id=_next_unique_clause_id(f"CL_{heading_number.replace('.', '_')}", used_clause_ids),
                        clause_number=heading_number,
                        title=heading_title or line,
                        page_start=page_number,
                        page_end=page_number,
                        chapter=chapter,
                        section=section,
                        subsection=subsection,
                        parent_id=parent_id,
                        ocr_scores=[ocr_confidence],
                    )
                    source_clause_id = current_clause.clause_id
                    continue

                if current_clause is None:
                    implicit_counter += 1
                    current_clause = ClauseAccumulator(
                        clause_id=_next_unique_clause_id(f"CL_P{page_number:04d}_{implicit_counter:03d}", used_clause_ids),
                        clause_number=None,
                        title=f"Page {page_number}",
                        page_start=page_number,
                        page_end=page_number,
                        chapter=chapter,
                        section=section,
                        subsection=subsection,
                        parent_id=last_finalized_clause_id,
                        ocr_scores=[ocr_confidence],
                    )

                current_clause.lines.append(line)
                source_clause_id = current_clause.clause_id
                _write_line_chunk(line, current_clause.clause_id, page_number, line_number, job, paths, counts)

                definition = parse_definition(line)
                if definition:
                    _write_definition(definition, current_clause, page_number, job, paths, counts, page_insights)

                if looks_like_equation(line):
                    _write_equation(line, current_clause, page_number, job, paths, counts, page_insights)

        if current_clause and current_clause.lines:
            record = _flush_clause(current_clause, job, paths, counts)
            _record_clause_insights(record, page_insights)
            if record.clause_number:
                number_to_clause_id[record.clause_number] = record.id

        clear_file(paths.json_path("page-insights.jsonl"))
        for page_number in selected_page_numbers:
            append_jsonl(paths.json_path("page-insights.jsonl"), page_insights[page_number].to_record())

        _initialize_markdown_headers(paths)
        _rebuild_markdown(paths)

        manifest.status = "parsed"
        manifest.updated_at_utc = datetime.now(timezone.utc).isoformat()
        manifest.object_counts.update(counts)
        manifest.object_counts["pages"] = len(selected_page_numbers)
        write_manifest(paths, manifest)
        progress("parse", "Parse stage completed.", 1.0)


def _reset_parse_outputs(paths: ProjectPaths) -> None:
    for name in ["clauses.jsonl", "definitions.jsonl", "tables.jsonl", "figures.jsonl", "equations.jsonl", "chunks.jsonl", "page-insights.jsonl", "line-items.jsonl"]:
        clear_file(paths.json_path(name))
    for name in ["clauses.md", "definitions.md", "tables.md", "figures.md", "equations.md"]:
        clear_file(paths.markdown_path(name))


def _extract_page_text(page, job: WorkerJobRequest, ocr_state: dict[str, bool | None] | None = None) -> tuple[str, float]:
    import fitz
    from PIL import Image

    native_lines = [clean_text(line) for line in page.get_text("text").splitlines() if clean_text(line)]
    if job.english_only:
        native_lines = keep_english_lines(native_lines)
    native_text = "\n".join(native_lines)
    native_confidence = 1.0 if native_lines else 0.0

    ocr_lines: list[str] = []
    ocr_average = 0.0

    if pytesseract is None:
        if ocr_state is not None:
            ocr_state["available"] = False
        return native_text, native_confidence

    if ocr_state is not None and ocr_state.get("available") is False:
        return native_text, native_confidence

    if job.tesseract_path:
        pytesseract.pytesseract.tesseract_cmd = job.tesseract_path

    try:
        pytesseract.get_tesseract_version()
    except (pytesseract.TesseractNotFoundError, FileNotFoundError):
        if ocr_state is not None:
            ocr_state["available"] = False
        return native_text, native_confidence

    if ocr_state is not None:
        ocr_state["available"] = True

    try:
        pixmap = page.get_pixmap(matrix=fitz.Matrix(2, 2), alpha=False)
        image = Image.frombytes("RGB", [pixmap.width, pixmap.height], pixmap.samples)
        data = pytesseract.image_to_data(
            image,
            lang="eng" if job.english_only else "eng+ara",
            output_type=pytesseract.Output.DICT,
        )
    except (pytesseract.TesseractNotFoundError, FileNotFoundError):
        if ocr_state is not None:
            ocr_state["available"] = False
        return native_text, native_confidence

    words = []
    confidences = []
    for word, confidence in zip(data.get("text", []), data.get("conf", [])):
        word = clean_text(word)
        if not word:
            continue
        words.append(word)
        try:
            confidence_value = float(confidence)
            if confidence_value >= 0:
                confidences.append(confidence_value / 100.0)
        except ValueError:
            continue

    ocr_text = clean_text(" ".join(words))
    if ocr_text:
        ocr_lines = [clean_text(item) for item in ocr_text.splitlines() if clean_text(item)]
        if not ocr_lines:
            ocr_lines = [ocr_text]
        if job.english_only:
            ocr_lines = keep_english_lines(ocr_lines)
    ocr_average = sum(confidences) / len(confidences) if confidences else 0.45

    merged_lines = _merge_lines_preserving_coverage(native_lines, ocr_lines)
    merged_text = "\n".join(merged_lines)
    if not merged_text:
        return native_text, native_confidence

    merged_confidence = max(native_confidence, ocr_average if ocr_lines else native_confidence)
    return merged_text, merged_confidence


def _merge_lines_preserving_coverage(native_lines: list[str], ocr_lines: list[str]) -> list[str]:
    merged: list[str] = []
    seen: set[str] = set()

    for line in native_lines + ocr_lines:
        normalized = clean_text(line)
        if not normalized:
            continue
        key = normalized.lower()
        if key in seen:
            continue
        seen.add(key)
        merged.append(normalized)

    return merged


def _flush_clause(clause: ClauseAccumulator, job: WorkerJobRequest, paths: ProjectPaths, counts: Counter) -> ClauseRecord:
    raw_text = "\n".join(clause.lines).strip()
    cleaned = clean_text(raw_text)
    language = detect_language(cleaned)
    ocr = sum(clause.ocr_scores) / len(clause.ocr_scores) if clause.ocr_scores else 0.0
    parsing = 0.9 if cleaned else 0.2
    structure = 0.95 if clause.clause_number else 0.6
    hierarchy = build_hierarchy(clause.clause_number, clause.chapter, clause.section, clause.subsection, clause.parent_id)

    record = ClauseRecord(
        id=clause.clause_id,
        document_id=job.document_id,
        object_type="clause",
        page_start=clause.page_start,
        page_end=clause.page_end,
        hierarchy=hierarchy,
        raw_text=raw_text,
        cleaned_text=cleaned,
        language=language,
        source_bbox=make_bbox(clause.page_start),
        confidence=make_confidence(ocr, parsing, structure),
        title=clause.title or clause.clause_number or f"Page {clause.page_start}",
        clause_number=clause.clause_number,
        referenced_clause_tokens=extract_clause_references(cleaned),
    )
    append_jsonl(paths.json_path("clauses.jsonl"), record)
    counts["clauses"] += 1

    _append_chunk(cleaned, record.id, record.page_start, "clause", job, paths, counts)

    return record


def _append_chunk(text: str, source_id: str, page: int, kind: str, job: WorkerJobRequest, paths: ProjectPaths, counts: Counter) -> None:
    normalized = clean_text(text)
    if not normalized:
        return

    for chunk in chunk_text(normalized, max_chars=900, overlap=120):
        chunk_record = ChunkRecord(
            id=f"CHK_{counts['chunks'] + 1:08d}",
            document_id=job.document_id,
            source_id=source_id,
            page=page,
            text=chunk,
            kind=kind,
        )
        append_jsonl(paths.json_path("chunks.jsonl"), chunk_record)
        counts["chunks"] += 1


def _write_line_chunk(line: str, source_clause_id: str, page_number: int, line_number: int, job: WorkerJobRequest, paths: ProjectPaths, counts: Counter) -> None:
    _append_chunk(
        text=f"[Line {line_number}] {line}",
        source_id=source_clause_id,
        page=page_number,
        kind="line",
        job=job,
        paths=paths,
        counts=counts,
    )


def _write_definition(definition_tuple: tuple[str, str], clause: ClauseAccumulator, page_number: int, job: WorkerJobRequest,
                      paths: ProjectPaths, counts: Counter, page_insights: dict[int, PageInsightAccumulator]) -> None:
    term, definition_text = definition_tuple
    record = DefinitionRecord(
        id=f"DEF_{clause.clause_id}_{counts['definitions'] + 1:03d}",
        document_id=job.document_id,
        object_type="definition",
        page_start=page_number,
        page_end=page_number,
        hierarchy=build_hierarchy(clause.clause_number, clause.chapter, clause.section, clause.subsection, clause.parent_id),
        raw_text=f"{term}: {definition_text}",
        cleaned_text=definition_text,
        language=detect_language(definition_text),
        source_bbox=make_bbox(page_number),
        confidence=make_confidence(0.95, 0.92, 0.85),
        term=term,
        aliases=[],
        definition_text=definition_text,
        source_clause_id=clause.clause_id,
    )
    append_jsonl(paths.json_path("definitions.jsonl"), record)
    counts["definitions"] += 1
    _append_chunk(
        text=f"{record.term}: {record.definition_text}",
        source_id=record.source_clause_id,
        page=page_number,
        kind="definition",
        job=job,
        paths=paths,
        counts=counts,
    )
    _record_page_kind(page_insights, page_number, "Definition", record.confidence.overall)


def _write_equation(equation_text: str, clause: ClauseAccumulator, page_number: int, job: WorkerJobRequest,
                    paths: ProjectPaths, counts: Counter, page_insights: dict[int, PageInsightAccumulator]) -> None:
    variables = [
        EquationVariable(symbol=symbol, name="", definition_id=None, unit=None, confidence=0.6)
        for symbol in extract_variables(equation_text)
    ]
    record = EquationRecord(
        id=f"EQ_{clause.clause_id}_{counts['equations'] + 1:03d}",
        document_id=job.document_id,
        object_type="equation",
        page_start=page_number,
        page_end=page_number,
        hierarchy=build_hierarchy(clause.clause_number, clause.chapter, clause.section, clause.subsection, clause.parent_id),
        raw_text=equation_text,
        cleaned_text=equation_text,
        language=detect_language(equation_text),
        source_bbox=make_bbox(page_number),
        confidence=make_confidence(0.95, 0.88, 0.82),
        equation_text=equation_text,
        latex=equation_text if "\\" in equation_text or "{" in equation_text else None,
        variables=variables,
        context_text=clean_text("\n".join(clause.lines[-3:] + [equation_text])),
        source_clause_id=clause.clause_id,
    )
    append_jsonl(paths.json_path("equations.jsonl"), record)
    counts["equations"] += 1
    _append_chunk(
        text=f"{record.equation_text}\nContext: {record.context_text}",
        source_id=record.source_clause_id,
        page=page_number,
        kind="equation",
        job=job,
        paths=paths,
        counts=counts,
    )
    _record_page_kind(page_insights, page_number, "Equation", record.confidence.overall)


def _extract_tables(pdf_page, page_number: int, job: WorkerJobRequest, paths: ProjectPaths,
                    source_clause_id: str, counts: Counter, page_insights: dict[int, PageInsightAccumulator]) -> None:
    tables = pdf_page.extract_tables() or []
    for index, table in enumerate(tables, start=1):
        sanitized_rows = [[clean_text(str(cell or "")) for cell in row] for row in table if row]
        if not sanitized_rows:
            continue
        headers = sanitized_rows[0]
        rows = sanitized_rows[1:] if len(sanitized_rows) > 1 else []
        record = TableRecord(
            id=f"TBL_P{page_number:04d}_{index:03d}",
            document_id=job.document_id,
            object_type="table",
            page_start=page_number,
            page_end=page_number,
            hierarchy=build_hierarchy(None, None, None, None, source_clause_id),
            raw_text="\n".join(" | ".join(row) for row in sanitized_rows),
            cleaned_text="\n".join(" | ".join(row) for row in sanitized_rows),
            language="mixed",
            source_bbox=make_bbox(page_number),
            confidence=make_confidence(0.95, 0.9, 0.78),
            caption=f"Table on page {page_number}",
            headers=headers,
            rows=rows,
            table_markdown=markdown_table(headers, rows),
            source_clause_id=source_clause_id,
        )
        append_jsonl(paths.json_path("tables.jsonl"), record)
        counts["tables"] += 1
        _append_chunk(
            text=f"{record.caption}\n{record.table_markdown}",
            source_id=record.source_clause_id,
            page=page_number,
            kind="table",
            job=job,
            paths=paths,
            counts=counts,
        )
        _record_page_kind(page_insights, page_number, "Table", record.confidence.overall)


def _extract_figures(document, page, page_number: int, job: WorkerJobRequest, paths: ProjectPaths,
                     source_clause_id: str, counts: Counter, page_lines: list[str],
                     page_insights: dict[int, PageInsightAccumulator]) -> None:
    images = page.get_images(full=True)
    caption = next((line for line in page_lines if line.lower().startswith("figure") or line.startswith("Ø´ÙƒÙ„")), None)
    for index, image_info in enumerate(images, start=1):
        xref = image_info[0]
        image_data = document.extract_image(xref)
        extension = image_data.get("ext", "png")
        image_path = paths.assets_dir / f"figure-p{page_number:04d}-{index:03d}.{extension}"
        image_path.write_bytes(image_data["image"])

        record = FigureRecord(
            id=f"FIG_P{page_number:04d}_{index:03d}",
            document_id=job.document_id,
            object_type="figure",
            page_start=page_number,
            page_end=page_number,
            hierarchy=build_hierarchy(None, None, None, None, source_clause_id),
            raw_text=caption or f"Figure extracted from page {page_number}",
            cleaned_text=caption or f"Figure extracted from page {page_number}",
            language=detect_language(caption or ""),
            source_bbox=make_bbox(page_number),
            confidence=make_confidence(0.95, 0.85, 0.72),
            caption=caption,
            image_path=str(image_path),
            source_clause_id=source_clause_id,
        )
        append_jsonl(paths.json_path("figures.jsonl"), record)
        counts["figures"] += 1
        _append_chunk(
            text=record.caption or record.cleaned_text,
            source_id=record.source_clause_id,
            page=page_number,
            kind="figure",
            job=job,
            paths=paths,
            counts=counts,
        )
        _record_page_kind(page_insights, page_number, "Figure", record.confidence.overall)


def _record_clause_insights(record: ClauseRecord, page_insights: dict[int, PageInsightAccumulator]) -> None:
    for page_number in range(record.page_start, record.page_end + 1):
        if page_number in page_insights:
            _record_page_kind(page_insights, page_number, "Clause", record.confidence.overall)


def _record_page_kind(page_insights: dict[int, PageInsightAccumulator], page_number: int, kind: str, confidence: float) -> None:
    insight = page_insights[page_number]
    if kind == "Clause":
        insight.clause_count += 1
    elif kind == "Definition":
        insight.definition_count += 1
    elif kind == "Table":
        insight.table_count += 1
    elif kind == "Figure":
        insight.figure_count += 1
    elif kind == "Equation":
        insight.equation_count += 1

    insight.kinds_present.add(kind)
    insight.add_confidence(confidence)


def _next_unique_clause_id(base_id: str, used_clause_ids: set[str]) -> str:
    candidate = base_id
    suffix = 2
    while candidate in used_clause_ids:
        candidate = f"{base_id}_{suffix:03d}"
        suffix += 1

    used_clause_ids.add(candidate)
    return candidate


def _update_hierarchy(number: str, chapter: str | None, section: str | None, subsection: str | None) -> tuple[str | None, str | None, str | None]:
    depth = number.count(".")
    if depth == 0:
        return number, None, None
    if depth == 1:
        return chapter, number, None
    return chapter, section, number


def _resolve_parent_id(number: str, number_to_clause_id: dict[str, str]) -> str | None:
    if "." not in number:
        return None
    return number_to_clause_id.get(number.rsplit(".", 1)[0])


def _initialize_markdown_headers(paths: ProjectPaths) -> None:
    headers = {
        "clauses.md": "# Clauses\n\n",
        "definitions.md": "# Definitions\n\n",
        "tables.md": "# Tables\n\n",
        "figures.md": "# Figures\n\n",
        "equations.md": "# Equations\n\n",
    }
    for name, header in headers.items():
        append_text(paths.markdown_path(name), header)


def _rebuild_markdown(paths: ProjectPaths) -> None:
    from aci_worker.storage import load_jsonl

    for clause in load_jsonl(paths.json_path("clauses.jsonl"), ClauseRecord):
        append_text(paths.markdown_path("clauses.md"), f"## {clause.id}\n\n{clause.cleaned_text}\n\n")
    for definition in load_jsonl(paths.json_path("definitions.jsonl"), DefinitionRecord):
        append_text(paths.markdown_path("definitions.md"), f"## {definition.term}\n\n{definition.definition_text}\n\n")
    for table in load_jsonl(paths.json_path("tables.jsonl"), TableRecord):
        append_text(paths.markdown_path("tables.md"), f"## {table.id}\n\n{table.table_markdown}\n\n")
    for figure in load_jsonl(paths.json_path("figures.jsonl"), FigureRecord):
        append_text(paths.markdown_path("figures.md"), f"## {figure.id}\n\n{figure.caption or figure.image_path}\n\n")
    for equation in load_jsonl(paths.json_path("equations.jsonl"), EquationRecord):
        append_text(paths.markdown_path("equations.md"), f"## {equation.id}\n\n{equation.equation_text}\n\n")
