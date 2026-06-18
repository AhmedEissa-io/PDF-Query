from __future__ import annotations

import json
import math
import re
import sys
from pathlib import Path
from typing import Iterable

from aci_worker.models import (
    BoundingBox,
    ConfidenceInfo,
    HierarchyInfo,
    ProgressEvent,
    as_progress,
    clamp_confidence,
    model_to_json,
)

CLAUSE_REF_PATTERN = re.compile(r"\b\d+(?:\.\d+){1,5}\b")
HEADING_PATTERN = re.compile(r"^(?P<number>\d+(?:\.\d+){0,5})\s*[-:.)]?\s*(?P<title>.+)?$")
DEFINITION_PATTERN = re.compile(r"^(?P<term>[A-Za-z\u0600-\u06FF][A-Za-z0-9\u0600-\u06FF()'/\-\s]{1,80})\s*[:\-]\s*(?P<definition>.+)$")
EQUATION_PATTERN = re.compile(r"[=≈≤≥∑√]")
VARIABLE_PATTERN = re.compile(r"[A-Za-z][A-Za-z0-9_']{0,15}")
ARABIC_CHAR_PATTERN = re.compile(r"[\u0600-\u06FF]")
LATIN_CHAR_PATTERN = re.compile(r"[A-Za-z]")
TABLE_SEPARATOR_PATTERN = re.compile(r"\s\|\s")
FIGURE_HINT_PATTERN = re.compile(r"^(figure|fig\.?)\s*\d*", re.IGNORECASE)


def emit_event(event: ProgressEvent) -> None:
    sys.stdout.write(model_to_json(event) + "\n")
    sys.stdout.flush()


def progress(stage: str, message: str, progress_value: float = 0.0) -> None:
    emit_event(as_progress("progress", stage, message, clamp_confidence(progress_value)))


def error(stage: str, message: str) -> None:
    emit_event(as_progress("error", stage, message, 0.0, is_error=True))


def result(stage: str, message: str, query_response=None) -> None:
    emit_event(as_progress("result", stage, message, 1.0, query_response=query_response))


def clean_text(text: str) -> str:
    cleaned = re.sub(r"[ \t]+", " ", text or "")
    cleaned = re.sub(r"\n{3,}", "\n\n", cleaned)
    return cleaned.strip()


def detect_language(text: str) -> str:
    arabic = sum(1 for char in text if "\u0600" <= char <= "\u06FF")
    latin = sum(1 for char in text if ("a" <= char.lower() <= "z"))
    if arabic and latin:
        return "mixed"
    if arabic:
        return "ar"
    return "en"


def is_english_focused(text: str) -> bool:
    sample = clean_text(text)
    if not sample:
        return False

    arabic = len(ARABIC_CHAR_PATTERN.findall(sample))
    latin = len(LATIN_CHAR_PATTERN.findall(sample))
    digits = sum(1 for char in sample if char.isdigit())

    if arabic == 0:
        return bool(latin or digits or looks_like_equation(sample))

    if latin == 0:
        return bool(digits and looks_like_equation(sample))

    return (latin + min(digits, 6)) >= (arabic * 2)


def keep_english_lines(lines: Iterable[str]) -> list[str]:
    filtered: list[str] = []
    for line in lines:
        cleaned = clean_text(line)
        if cleaned and is_english_focused(cleaned):
            filtered.append(cleaned)
    return filtered


def make_bbox(page: int, x0: float = 0.0, y0: float = 0.0, x1: float = 0.0, y1: float = 0.0) -> BoundingBox:
    return BoundingBox(page=page, x0=x0, y0=y0, x1=x1, y1=y1)


def make_confidence(ocr: float, parsing: float, structure: float) -> ConfidenceInfo:
    overall = clamp_confidence((0.35 * ocr) + (0.35 * parsing) + (0.30 * structure))
    return ConfidenceInfo(
        ocr=clamp_confidence(ocr),
        parsing=clamp_confidence(parsing),
        structure=clamp_confidence(structure),
        overall=overall,
    )


def build_hierarchy(number: str | None, chapter: str | None, section: str | None, subsection: str | None,
                    parent_id: str | None) -> HierarchyInfo:
    clause_path = number.split(".") if number else []
    return HierarchyInfo(
        chapter=chapter,
        section=section,
        subsection=subsection,
        clause_path=clause_path,
        parent_id=parent_id,
    )


def chunk_text(text: str, max_chars: int = 1200, overlap: int = 120) -> list[str]:
    cleaned = clean_text(text)
    if not cleaned:
        return []
    if len(cleaned) <= max_chars:
        return [cleaned]

    chunks: list[str] = []
    start = 0
    while start < len(cleaned):
        end = min(len(cleaned), start + max_chars)
        chunk = cleaned[start:end]
        if end < len(cleaned):
            last_break = max(chunk.rfind(". "), chunk.rfind("\n"))
            if last_break > max_chars // 2:
                end = start + last_break + 1
                chunk = cleaned[start:end]
        chunks.append(chunk.strip())
        start = end if end >= len(cleaned) else max(start + 1, end - overlap)
    return [item for item in chunks if item]


def extract_clause_references(text: str) -> list[str]:
    return sorted(set(CLAUSE_REF_PATTERN.findall(text or "")))


def parse_heading(line: str) -> tuple[str | None, str | None]:
    match = HEADING_PATTERN.match(line.strip())
    if not match:
        return None, None
    number = match.group("number")
    title = clean_text(match.group("title") or "") or None
    return number, title


def parse_definition(line: str) -> tuple[str, str] | None:
    match = DEFINITION_PATTERN.match(line.strip())
    if not match:
        return None
    term = clean_text(match.group("term"))
    definition = clean_text(match.group("definition"))
    if len(term) > 80 or len(definition) < 5:
        return None
    return term, definition


def looks_like_equation(line: str) -> bool:
    line = line.strip()
    if len(line) < 4:
        return False
    if line.startswith("="):
        return False

    explicit_relation = re.search(r"[A-Za-z0-9\)\]]\s*[=≈≤≥]\s*[A-Za-z0-9\(\[]", line)
    has_symbolic_math = bool(re.search(r"(∑|√|[\+\-\*/\^])", line))
    has_variable_like = len(VARIABLE_PATTERN.findall(line)) >= 2
    has_digit = any(char.isdigit() for char in line)

    if explicit_relation and (has_variable_like or has_digit):
        return True

    if has_symbolic_math and has_variable_like and has_digit:
        return True

    if EQUATION_PATTERN.search(line) and explicit_relation:
        return True

    return False


def classify_line_kind(line: str) -> str:
    cleaned = clean_text(line)
    if not cleaned:
        return "empty"

    heading_number, _ = parse_heading(cleaned)
    if heading_number:
        return "heading"

    if parse_definition(cleaned):
        return "definition"

    if looks_like_equation(cleaned):
        return "equation"

    if TABLE_SEPARATOR_PATTERN.search(cleaned):
        return "table-row"

    if FIGURE_HINT_PATTERN.search(cleaned):
        return "figure-caption"

    return "text"


def extract_variables(equation_text: str) -> list[str]:
    candidates = VARIABLE_PATTERN.findall(equation_text)
    ignored = {"if", "for", "and", "or", "min", "max", "sin", "cos", "tan"}
    values = []
    for candidate in candidates:
        normalized = candidate.lower()
        if normalized in ignored:
            continue
        if candidate not in values:
            values.append(candidate)
    return values


def markdown_table(headers: list[str], rows: list[list[str]]) -> str:
    if not headers:
        return ""
    normalized_headers = [cell or "" for cell in headers]
    separator = ["---" for _ in normalized_headers]
    lines = [
        "| " + " | ".join(normalized_headers) + " |",
        "| " + " | ".join(separator) + " |",
    ]
    for row in rows:
        padded = row + [""] * max(0, len(normalized_headers) - len(row))
        lines.append("| " + " | ".join(padded[: len(normalized_headers)]) + " |")
    return "\n".join(lines)


def cosine_similarity(left: Iterable[float], right: Iterable[float]) -> float:
    left_values = list(left)
    right_values = list(right)
    if not left_values or not right_values or len(left_values) != len(right_values):
        return 0.0

    numerator = sum(a * b for a, b in zip(left_values, right_values))
    left_norm = math.sqrt(sum(value * value for value in left_values))
    right_norm = math.sqrt(sum(value * value for value in right_values))
    if left_norm == 0 or right_norm == 0:
        return 0.0
    return numerator / (left_norm * right_norm)


def reciprocal_rank_fusion(rankings: list[list[str]], k: int = 60) -> dict[str, float]:
    scores: dict[str, float] = {}
    for ranked in rankings:
        for index, item_id in enumerate(ranked, start=1):
            scores[item_id] = scores.get(item_id, 0.0) + (1.0 / (k + index))
    return scores


def extract_json_object(text: str) -> dict:
    text = text.strip()
    if not text:
        return {}
    try:
        return json.loads(text)
    except json.JSONDecodeError:
        start = text.find("{")
        end = text.rfind("}")
        if start >= 0 and end > start:
            return json.loads(text[start : end + 1])
        raise


def ensure_parent(path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
