from __future__ import annotations

import json
import re
import sqlite3
from collections import Counter, defaultdict
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Optional

from pydantic import ValidationError

from aci_worker.models import (
    ClauseRecord,
    DefinitionRecord,
    EquationRecord,
    FigureRecord,
    QueryIntent,
    QueryReport,
    QueryResponse,
    RelationshipRecord,
    ReportChart,
    ReportChartPoint,
    ReportCitation,
    ReportEquationItem,
    ReportFinding,
    ReportModelAnswer,
    ReportSection,
    SourceSnippet,
    TableRecord,
    VectorRecord,
    WorkerJobRequest,
    clamp_confidence,
)
from aci_worker.providers.base import ProviderError
from aci_worker.providers.factory import create_provider
from aci_worker.storage import ProjectPaths, load_jsonl
from aci_worker.utils import clean_text, cosine_similarity, progress, reciprocal_rank_fusion, result

ARABIC_CHAR_PATTERN = re.compile(r"[\u0600-\u06FF]")
INTENT_TYPES = {
    "definition",
    "comparison",
    "formula",
    "table-driven",
    "figure-driven",
    "compliance",
    "checklist",
    "general",
}
TARGET_MAP = {
    "definition": {"definitions", "clauses"},
    "comparison": {"clauses", "relationships", "equations"},
    "formula": {"equations", "definitions", "clauses"},
    "table-driven": {"tables", "clauses", "relationships"},
    "figure-driven": {"figures", "clauses", "relationships"},
    "compliance": {"clauses", "relationships", "definitions"},
    "checklist": {"clauses", "relationships", "definitions"},
    "general": {"clauses", "equations", "definitions"},
}

@dataclass
class ReferencedEvidenceBundle:
    clause_ids: list[str]
    definitions: list[DefinitionRecord]
    tables: list[TableRecord]
    figures: list[FigureRecord]
    equations: list[EquationRecord]
    relations: list[RelationshipRecord]


def _build_low_evidence_diagnostics(
    question: str,
    intent: QueryIntent,
    grounding_confidence: float,
    source_count: int,
    equation_count: int,
    relation_count: int,
) -> str:
    return clean_text(
        "\n".join([
            "Query diagnostics:",
            "Structured model synthesis was skipped.",
            "Reason: grounded evidence did not meet the minimum safety threshold.",
            f"Question: {question}",
            f"Intent: {intent.intent_type}",
            f"Grounding confidence: {grounding_confidence:.3f} (required >= 0.180)",
            f"Retrieved clause sources: {source_count}",
            f"Retrieved equations: {equation_count}",
            f"Retrieved relationship edges: {relation_count}",
            "Suggested next step: broaden parsing coverage or ask a narrower question tied to the document language and terminology.",
        ])
    )


def _build_synthesis_diagnostics(
    provider_key: str,
    model_name: str,
    exc: Optional[Exception],
    grounding_confidence: float,
    source_count: int,
    equation_count: int,
    relation_count: int,
) -> str:
    if exc is None:
        status = "Structured model synthesis succeeded."
        reason = "The query model returned valid grounded JSON and passed the English-only guard."
    elif isinstance(exc, ProviderError):
        status = "Structured model synthesis failed."
        reason = f"Provider request failed: {clean_text(str(exc))[:400]}"
    elif isinstance(exc, ValidationError):
        status = "Structured model synthesis failed."
        reason = "The model response did not match the required JSON schema for the report payload."
    elif isinstance(exc, ValueError) and "non-English" in str(exc):
        status = "Structured model synthesis was rejected."
        reason = "The model response contained non-English text, so the English-only guard forced a deterministic fallback."
    else:
        status = "Structured model synthesis failed."
        reason = clean_text(str(exc))[:400] if exc is not None else "Unknown reason."

    return clean_text(
        "\n".join([
            "Query diagnostics:",
            status,
            f"Provider: {provider_key or 'unknown'}",
            f"Model: {model_name or 'default'}",
            f"Reason: {reason}",
            f"Grounding confidence before synthesis: {grounding_confidence:.3f}",
            f"Clause sources passed to synthesis: {source_count}",
            f"Equations passed to synthesis: {equation_count}",
            f"Relationship edges passed to synthesis: {relation_count}",
        ])
    )


def run(job: WorkerJobRequest) -> QueryResponse:
    if not job.question:
        raise ValueError("question is required for query.")

    question = clean_text(job.question)
    if not question:
        raise ValueError("question is required for query.")

    paths = ProjectPaths(job.project_directory)
    vectors = load_jsonl(paths.vector_path("vectors.jsonl"), VectorRecord)
    equations = load_jsonl(paths.json_path("equations.jsonl"), EquationRecord)
    relations = load_jsonl(paths.json_path("relations.jsonl"), RelationshipRecord)
    clauses = load_jsonl(paths.json_path("clauses.jsonl"), ClauseRecord)
    definitions = load_jsonl(paths.json_path("definitions.jsonl"), DefinitionRecord)
    tables = load_jsonl(paths.json_path("tables.jsonl"), TableRecord)
    figures = load_jsonl(paths.json_path("figures.jsonl"), FigureRecord)

    progress("query", "Loaded keyword, vector, graph, and structured artifacts.", 0.08)

    try:
        provider = create_provider(job.query_model.provider_key, job.providers)
    except ProviderError:
        provider = None

    intent = _analyze_prompt_intent(question, provider, job)
    progress("query", f"Prompt intent classified as '{intent.intent_type}'.", 0.16)

    target_results = _resolve_balanced_result_count(job.max_results)
    candidate_limit = max(target_results * 4, 20)
    keyword_hits = _run_keyword_search(paths.vector_path("keyword.db"), question, candidate_limit)
    progress("query", f"Keyword search returned {len(keyword_hits)} hits.", 0.27)

    embed_provider = create_provider("ollama", job.providers)
    embedding_model = job.embedding_model or "mxbai-embed-large:latest"
    question_embedding = embed_provider.embed_texts(embedding_model, [question])[0]
    vector_hits = sorted(
        (
            (vector.source_id, cosine_similarity(question_embedding, vector.embedding), vector.page, vector.text)
            for vector in vectors
        ),
        key=lambda item: item[1],
        reverse=True,
    )[:candidate_limit]
    progress("query", f"Vector search returned {len(vector_hits)} hits.", 0.4)

    rankings = [[item[0] for item in keyword_hits], [item[0] for item in vector_hits]]
    fused_scores = reciprocal_rank_fusion(rankings)
    clause_index = {clause.id: clause for clause in clauses}
    ranked_source_ids = [
        source_id
        for source_id, _ in sorted(fused_scores.items(), key=lambda pair: pair[1], reverse=True)
        if source_id in clause_index
    ]

    selected_source_ids = _plan_source_selection(
        ranked_source_ids=ranked_source_ids,
        fused_scores=fused_scores,
        clause_index=clause_index,
        relations=relations,
        definitions=definitions,
        tables=tables,
        figures=figures,
        equations=equations,
        intent=intent,
        question=question,
        limit=target_results,
    )
    progress("query", f"Retrieval planner selected {len(selected_source_ids)} clause sources.", 0.52)

    related_equation_ids = _collect_related_equation_ids(selected_source_ids, relations, equations)
    equation_index = {equation.id: equation for equation in equations}
    selected_equations = [equation_index[equation_id] for equation_id in related_equation_ids if equation_id in equation_index][:8]
    definition_index = {definition.id: definition for definition in definitions}
    table_index = {table.id: table for table in tables}
    figure_index = {figure.id: figure for figure in figures}
    referenced_bundle = _collect_referenced_evidence(
        selected_source_ids=selected_source_ids,
        related_equation_ids=related_equation_ids,
        relations=relations,
        clause_index=clause_index,
        definition_index=definition_index,
        table_index=table_index,
        figure_index=figure_index,
        equation_index=equation_index,
    )
    expanded_source_ids = _merge_unique_ids(selected_source_ids, referenced_bundle.clause_ids)
    source_snippets = [
        SourceSnippet(id=clause_index[source_id].id, page=clause_index[source_id].page_start, excerpt=clause_index[source_id].cleaned_text[:700])
        for source_id in expanded_source_ids
        if source_id in clause_index
    ]
    selected_equations = _merge_unique_records(selected_equations, referenced_bundle.equations, lambda item: item.id)[:12]
    related_equation_ids = [equation.id for equation in selected_equations]
    relevant_relations = _merge_unique_records(
        _select_relevant_relationships(expanded_source_ids, related_equation_ids, relations, limit=24),
        referenced_bundle.relations,
        lambda item: item.id,
    )[:36]

    grounding_confidence = clamp_confidence(max((fused_scores.get(source_id, 0.0) for source_id in selected_source_ids), default=0.0) * 8)
    if not selected_source_ids or grounding_confidence < 0.18:
        diagnostics = _build_low_evidence_diagnostics(
            question=question,
            intent=intent,
            grounding_confidence=grounding_confidence,
            source_count=len(source_snippets),
            equation_count=len(selected_equations),
            relation_count=len(relevant_relations),
        )
        low_evidence_report = _build_deterministic_report(
            question=question,
            answer="Insufficient grounded evidence was found in the local project to answer this question safely.",
            confidence=grounding_confidence,
            intent=intent,
            source_snippets=source_snippets,
            equation_records=selected_equations,
            relevant_relations=relevant_relations,
            clause_index=clause_index,
            definition_records=referenced_bundle.definitions,
            table_records=referenced_bundle.tables,
            figure_records=referenced_bundle.figures,
            coverage_note=diagnostics,
        )
        response = QueryResponse(
            status="InsufficientEvidence",
            question=question,
            answer=low_evidence_report.executive_summary,
            diagnostics=diagnostics,
            confidence=grounding_confidence,
            source_ids=expanded_source_ids,
            sources=source_snippets,
            related_equation_ids=related_equation_ids,
            intent=intent,
            report=low_evidence_report,
        )
        result("query", "Query completed with insufficient evidence.", response)
        return response

    try:
        if provider is None:
            provider = create_provider(job.query_model.provider_key, job.providers)

        answer, model_confidence, filtered_source_ids, filtered_equation_ids, report = _compose_structured_report(
            provider=provider,
            model_name=job.query_model.model,
            question=question,
            intent=intent,
            source_snippets=source_snippets,
            selected_equations=selected_equations,
            relevant_relations=relevant_relations,
            allowed_source_ids=expanded_source_ids,
            allowed_equation_ids=related_equation_ids,
            grounding_confidence=grounding_confidence,
            clause_index=clause_index,
            definitions=referenced_bundle.definitions,
            tables=referenced_bundle.tables,
            figures=referenced_bundle.figures,
        )

        if _contains_non_english(answer) or _report_contains_non_english(report):
            raise ValueError("non-English content detected in model report output")

        diagnostics = _build_synthesis_diagnostics(
            provider_key=job.query_model.provider_key,
            model_name=job.query_model.model,
            exc=None,
            grounding_confidence=grounding_confidence,
            source_count=len(filtered_source_ids),
            equation_count=len(filtered_equation_ids),
            relation_count=len(relevant_relations),
        )
        response = QueryResponse(
            status="Ok",
            question=question,
            answer=answer,
            diagnostics=diagnostics,
            confidence=model_confidence,
            source_ids=filtered_source_ids,
            sources=[snippet for snippet in source_snippets if snippet.id in filtered_source_ids],
            related_equation_ids=filtered_equation_ids,
            intent=intent,
            report=report,
        )
    except (ProviderError, ValidationError, ValueError, TypeError) as exc:
        diagnostics = _build_synthesis_diagnostics(
            provider_key=job.query_model.provider_key,
            model_name=job.query_model.model,
            exc=exc,
            grounding_confidence=grounding_confidence,
            source_count=len(source_snippets),
            equation_count=len(selected_equations),
            relation_count=len(relevant_relations),
        )
        fallback_answer = (
            f"A deterministic grounded report was generated from {len(source_snippets)} clause source(s), "
            f"{len(selected_equations)} equation(s), {len(referenced_bundle.definitions)} definition(s), "
            f"{len(referenced_bundle.tables)} table(s), {len(referenced_bundle.figures)} figure(s), "
            f"and {len(relevant_relations)} relationship edge(s) "
            "because structured model synthesis was unavailable."
        )
        fallback_report = _build_deterministic_report(
            question=question,
            answer=fallback_answer,
            confidence=grounding_confidence,
            intent=intent,
            source_snippets=source_snippets,
            equation_records=selected_equations,
            relevant_relations=relevant_relations,
            clause_index=clause_index,
            definition_records=referenced_bundle.definitions,
            table_records=referenced_bundle.tables,
            figure_records=referenced_bundle.figures,
            coverage_note=diagnostics,
        )
        response = QueryResponse(
            status="Ok",
            question=question,
            answer=fallback_answer,
            diagnostics=diagnostics,
            confidence=grounding_confidence,
            source_ids=expanded_source_ids,
            sources=source_snippets,
            related_equation_ids=related_equation_ids,
            intent=intent,
            report=fallback_report,
        )

    result("query", "Query completed.", response)
    return response


def _analyze_prompt_intent(question: str, provider, job: WorkerJobRequest) -> QueryIntent:
    heuristic = _heuristic_intent(question)
    if provider is None:
        return heuristic

    system_prompt = (
        "Classify engineering question intent for grounded retrieval. "
        "Return strict JSON with keys: intent_type, retrieval_targets, response_style. "
        "intent_type must be one of: definition, comparison, formula, table-driven, figure-driven, compliance, checklist, general. "
        "retrieval_targets can include: clauses, equations, definitions, tables, figures, relationships."
    )
    user_prompt = f"Question:\n{question}\n\nReturn JSON only."

    try:
        payload = provider.generate_json(job.query_model.model, system_prompt, user_prompt)
        parsed = QueryIntent.model_validate(payload)
        return _sanitize_intent(parsed, fallback=heuristic)
    except (ProviderError, ValidationError, ValueError, TypeError):
        return heuristic


def _heuristic_intent(question: str) -> QueryIntent:
    normalized = question.lower()
    intent_type = "general"

    if any(term in normalized for term in ["equation", "formula", "calculate", "compute", "derive", "solve"]):
        intent_type = "formula"
    elif any(term in normalized for term in ["table", "tabulated", "column", "row"]):
        intent_type = "table-driven"
    elif any(term in normalized for term in ["figure", "diagram", "image", "illustration"]):
        intent_type = "figure-driven"
    elif any(term in normalized for term in ["compare", "difference", "versus", "vs"]):
        intent_type = "comparison"
    elif any(term in normalized for term in ["define", "definition", "what is", "meaning of"]):
        intent_type = "definition"
    elif any(term in normalized for term in ["checklist", "steps", "procedure"]):
        intent_type = "checklist"
    elif any(term in normalized for term in ["requirement", "must", "shall", "compliance"]):
        intent_type = "compliance"

    retrieval_targets = sorted(TARGET_MAP.get(intent_type, TARGET_MAP["general"]))
    return QueryIntent(intent_type=intent_type, retrieval_targets=retrieval_targets, response_style="balanced")


def _sanitize_intent(intent: QueryIntent, fallback: QueryIntent) -> QueryIntent:
    intent_type = intent.intent_type.strip().lower()
    if intent_type not in INTENT_TYPES:
        intent_type = fallback.intent_type

    allowed_targets = {"clauses", "equations", "definitions", "tables", "figures", "relationships"}
    targets = sorted({
        target.strip().lower()
        for target in intent.retrieval_targets
        if isinstance(target, str) and target.strip().lower() in allowed_targets
    })
    if not targets:
        targets = sorted(TARGET_MAP.get(intent_type, TARGET_MAP["general"]))

    style = (intent.response_style or "").strip().lower() or "balanced"
    if style not in {"balanced", "concise", "deep"}:
        style = "balanced"

    return QueryIntent(intent_type=intent_type, retrieval_targets=targets, response_style=style)


def _resolve_balanced_result_count(max_results: int) -> int:
    bounded = max(1, max_results)
    return max(10, min(12, bounded))


def _plan_source_selection(
    ranked_source_ids: list[str],
    fused_scores: dict[str, float],
    clause_index: dict[str, ClauseRecord],
    relations: list[RelationshipRecord],
    definitions: list[DefinitionRecord],
    tables: list[TableRecord],
    figures: list[FigureRecord],
    equations: list[EquationRecord],
    intent: QueryIntent,
    question: str,
    limit: int,
) -> list[str]:
    question_tokens = _tokenize_for_match(question)
    artifact_map = _build_artifact_map(definitions, tables, figures, equations)
    target_set = set(intent.retrieval_targets)
    if not target_set:
        target_set = TARGET_MAP.get(intent.intent_type, TARGET_MAP["general"])

    scored_ids = []
    for source_id in ranked_source_ids:
        if source_id not in clause_index:
            continue
        kinds = artifact_map.get(source_id, {"clauses"})
        clause = clause_index[source_id]
        source_tokens = _tokenize_for_match(clause.cleaned_text)
        token_overlap = _token_overlap_ratio(question_tokens, source_tokens)
        bonus = 0.0
        if "clauses" in target_set:
            bonus += 0.005
        bonus += 0.02 * len(kinds.intersection(target_set))
        score = fused_scores.get(source_id, 0.0) + bonus + (token_overlap * 0.25)
        scored_ids.append((source_id, score, token_overlap))

    scored_ids.sort(key=lambda item: item[1], reverse=True)
    relevance_gated = [item for item in scored_ids if item[2] >= 0.08]
    if relevance_gated:
        scored_ids = relevance_gated

    selected: list[str] = []
    used_pages: set[int] = set()
    used_kinds: set[str] = set()

    for source_id, _, _ in scored_ids:
        if len(selected) >= min(limit, max(4, limit // 2)):
            break
        page = clause_index[source_id].page_start
        if page in used_pages:
            continue
        selected.append(source_id)
        used_pages.add(page)
        used_kinds.update(artifact_map.get(source_id, {"clauses"}))

    for source_id, _, _ in scored_ids:
        if len(selected) >= limit:
            break
        if source_id in selected:
            continue
        kinds = artifact_map.get(source_id, {"clauses"})
        if kinds and not kinds.issubset(used_kinds):
            selected.append(source_id)
            used_kinds.update(kinds)

    for source_id, _, _ in scored_ids:
        if len(selected) >= limit:
            break
        if source_id not in selected:
            selected.append(source_id)

    expanded = _expand_by_relationships(selected, relations, clause_index)
    for source_id in expanded:
        if len(selected) >= limit:
            break
        if source_id not in selected:
            selected.append(source_id)

    return selected[:limit]


def _build_artifact_map(
    definitions: list[DefinitionRecord],
    tables: list[TableRecord],
    figures: list[FigureRecord],
    equations: list[EquationRecord],
) -> dict[str, set[str]]:
    artifact_map: dict[str, set[str]] = defaultdict(set)
    for definition in definitions:
        artifact_map[definition.source_clause_id].add("definitions")
    for table in tables:
        artifact_map[table.source_clause_id].add("tables")
    for figure in figures:
        artifact_map[figure.source_clause_id].add("figures")
    for equation in equations:
        artifact_map[equation.source_clause_id].add("equations")
    return artifact_map


def _expand_by_relationships(
    selected_source_ids: list[str],
    relations: list[RelationshipRecord],
    clause_index: dict[str, ClauseRecord],
) -> list[str]:
    selected = set(selected_source_ids)
    neighbors: list[str] = []
    for relation in relations:
        if relation.source_id in selected and relation.target_id in clause_index and relation.target_id not in selected:
            neighbors.append(relation.target_id)
        if relation.target_id in selected and relation.source_id in clause_index and relation.source_id not in selected:
            neighbors.append(relation.source_id)
    return neighbors


def _collect_related_equation_ids(
    selected_source_ids: list[str],
    relations: list[RelationshipRecord],
    equations: list[EquationRecord],
) -> list[str]:
    selected_set = set(selected_source_ids)
    equation_ids = {
        relation.target_id
        for relation in relations
        if relation.source_id in selected_set and relation.target_id.startswith("EQ_")
    }
    equation_ids.update(equation.id for equation in equations if equation.source_clause_id in selected_set)
    return sorted(equation_ids)


def _select_relevant_relationships(
    selected_source_ids: list[str],
    related_equation_ids: list[str],
    relations: list[RelationshipRecord],
    limit: int,
) -> list[RelationshipRecord]:
    source_set = set(selected_source_ids)
    equation_set = set(related_equation_ids)
    filtered = [
        relation
        for relation in relations
        if relation.source_id in source_set
        or relation.target_id in source_set
        or relation.source_id in equation_set
        or relation.target_id in equation_set
    ]
    filtered.sort(key=lambda item: item.confidence, reverse=True)
    return filtered[:limit]



def _collect_referenced_evidence(
    selected_source_ids: list[str],
    related_equation_ids: list[str],
    relations: list[RelationshipRecord],
    clause_index: dict[str, ClauseRecord],
    definition_index: dict[str, DefinitionRecord],
    table_index: dict[str, TableRecord],
    figure_index: dict[str, FigureRecord],
    equation_index: dict[str, EquationRecord],
) -> ReferencedEvidenceBundle:
    outgoing_relations: dict[str, list[RelationshipRecord]] = defaultdict(list)
    for relation in relations:
        outgoing_relations[relation.source_id].append(relation)

    clause_ids: list[str] = []
    definition_ids: list[str] = []
    table_ids: list[str] = []
    figure_ids: list[str] = []
    equation_ids: list[str] = []
    relation_ids: set[str] = set()
    selected_clauses = set(selected_source_ids)

    def remember_relation(relation: RelationshipRecord) -> None:
        relation_ids.add(relation.id)

    def add_clause(clause_id: str) -> None:
        if clause_id in clause_index and clause_id not in selected_clauses and clause_id not in clause_ids:
            clause_ids.append(clause_id)

    def add_definition(definition_id: str) -> None:
        if definition_id in definition_index and definition_id not in definition_ids:
            definition_ids.append(definition_id)
            add_clause(definition_index[definition_id].source_clause_id)

    def add_table(table_id: str) -> None:
        if table_id in table_index and table_id not in table_ids:
            table_ids.append(table_id)
            add_clause(table_index[table_id].source_clause_id)

    def add_figure(figure_id: str) -> None:
        if figure_id in figure_index and figure_id not in figure_ids:
            figure_ids.append(figure_id)
            add_clause(figure_index[figure_id].source_clause_id)

    def add_equation(equation_id: str) -> None:
        if equation_id in equation_index and equation_id not in equation_ids and equation_id not in related_equation_ids:
            equation_ids.append(equation_id)
            add_clause(equation_index[equation_id].source_clause_id)

    def consume_relation_targets(source_id: str) -> None:
        for relation in outgoing_relations.get(source_id, []):
            relation_type = relation.relation_type.strip().lower()
            if relation_type == "references":
                add_clause(relation.target_id)
                remember_relation(relation)
            elif relation_type == "defines":
                add_definition(relation.target_id)
                remember_relation(relation)
            elif relation_type == "has_table":
                add_table(relation.target_id)
                remember_relation(relation)
            elif relation_type == "has_figure":
                add_figure(relation.target_id)
                remember_relation(relation)
            elif relation_type == "has_equation":
                add_equation(relation.target_id)
                remember_relation(relation)
            elif relation_type == "uses_variable":
                add_definition(relation.target_id)
                remember_relation(relation)

    for source_id in selected_source_ids:
        consume_relation_targets(source_id)

    for source_id in clause_ids[:12]:
        consume_relation_targets(source_id)

    for equation_id in _merge_unique_ids(related_equation_ids, equation_ids):
        consume_relation_targets(equation_id)

    bundled_relations = [relation for relation in relations if relation.id in relation_ids]
    return ReferencedEvidenceBundle(
        clause_ids=clause_ids[:10],
        definitions=[definition_index[definition_id] for definition_id in definition_ids[:12] if definition_id in definition_index],
        tables=[table_index[table_id] for table_id in table_ids[:6] if table_id in table_index],
        figures=[figure_index[figure_id] for figure_id in figure_ids[:6] if figure_id in figure_index],
        equations=[equation_index[equation_id] for equation_id in equation_ids[:8] if equation_id in equation_index],
        relations=bundled_relations[:24],
    )


def _merge_unique_ids(primary: list[str], secondary: list[str]) -> list[str]:
    merged: list[str] = []
    seen: set[str] = set()
    for item in primary + secondary:
        if not item or item in seen:
            continue
        seen.add(item)
        merged.append(item)
    return merged


def _merge_unique_records(primary: list, secondary: list, key_selector) -> list:
    merged: list = []
    seen: set[str] = set()
    for item in primary + secondary:
        key = key_selector(item)
        if not key or key in seen:
            continue
        seen.add(key)
        merged.append(item)
    return merged


def _compose_structured_report(
    provider,
    model_name: str,
    question: str,
    intent: QueryIntent,
    source_snippets: list[SourceSnippet],
    selected_equations: list[EquationRecord],
    relevant_relations: list[RelationshipRecord],
    allowed_source_ids: list[str],
    allowed_equation_ids: list[str],
    grounding_confidence: float,
    clause_index: dict[str, ClauseRecord],
    definitions: list[DefinitionRecord],
    tables: list[TableRecord],
    figures: list[FigureRecord],
) -> tuple[str, float, list[str], list[str], QueryReport]:
    system_prompt = (
        "You produce English-only grounded engineering reports. "
        "Return strict JSON with keys: answer, executive_summary, sections, findings, charts, source_ids, related_equation_ids, confidence. "
        "sections is a list of {heading, body}. "
        "findings is a list of {title, insight, claim_source_ids}. "
        "charts is a list of {title, chart_type, summary, points, provenance_source_ids}; "
        "points is a list of {label, value, source_id}. "
        "Never cite source ids outside the provided source list. "
        "When a clause references another clause, definition, table, figure, or equation, pull that referenced content into the explanation. "
        "Do not answer with only 'see reference X'; summarize what the referenced evidence says. "
        "Do not output Arabic text."
    )

    user_payload = {
        "question": question,
        "intent": intent.model_dump(mode="json"),
        "sources": [
            {"id": snippet.id, "page": snippet.page, "excerpt": snippet.excerpt[:380]}
            for snippet in source_snippets[:12]
        ],
        "definitions": [
            {
                "id": definition.id,
                "term": definition.term,
                "page": definition.page_start,
                "source_clause_id": definition.source_clause_id,
                "definition_text": definition.definition_text[:320],
            }
            for definition in definitions[:10]
        ],
        "tables": [
            {
                "id": table.id,
                "caption": table.caption or table.id,
                "page": table.page_start,
                "source_clause_id": table.source_clause_id,
                "table_markdown": table.table_markdown[:420],
            }
            for table in tables[:6]
        ],
        "figures": [
            {
                "id": figure.id,
                "caption": figure.caption or figure.id,
                "page": figure.page_start,
                "source_clause_id": figure.source_clause_id,
            }
            for figure in figures[:6]
        ],
        "equations": [
            {
                "id": equation.id,
                "source_clause_id": equation.source_clause_id,
                "page": equation.page_start,
                "equation_text": equation.equation_text[:260],
                "context_text": equation.context_text[:240],
            }
            for equation in selected_equations[:8]
        ],
        "relationships": [
            {
                "source_id": relation.source_id,
                "target_id": relation.target_id,
                "relation_type": relation.relation_type,
                "confidence": relation.confidence,
            }
            for relation in relevant_relations[:20]
        ],
        "artifact_counts": {"definitions": len(definitions), "tables": len(tables), "figures": len(figures)},
        "constraints": {
            "allowed_source_ids": allowed_source_ids,
            "allowed_equation_ids": allowed_equation_ids,
        },
    }
    user_prompt = f"Generate a grounded report JSON from this payload:\n{json.dumps(user_payload, ensure_ascii=False, indent=2)}"

    model_answer = ReportModelAnswer.model_validate(provider.generate_json(model_name, system_prompt, user_prompt))
    filtered_source_ids = [source_id for source_id in model_answer.source_ids if source_id in allowed_source_ids] or allowed_source_ids[: min(5, len(allowed_source_ids))]
    filtered_equation_ids = [equation_id for equation_id in model_answer.related_equation_ids if equation_id in allowed_equation_ids] or allowed_equation_ids[: min(6, len(allowed_equation_ids))]

    sections = [
        ReportSection(
            heading=clean_text(section.heading) or "Section",
            body=clean_text(section.body) or "No details were generated for this section.",
        )
        for section in model_answer.sections[:6]
        if clean_text(section.heading) or clean_text(section.body)
    ]

    findings = []
    for finding in model_answer.findings[:8]:
        claim_source_ids = [source_id for source_id in finding.claim_source_ids if source_id in filtered_source_ids]
        if not claim_source_ids and filtered_source_ids:
            claim_source_ids = [filtered_source_ids[0]]
        findings.append(
            ReportFinding(
                title=clean_text(finding.title) or "Grounded finding",
                insight=clean_text(finding.insight) or "No finding detail was generated.",
                claim_source_ids=claim_source_ids,
            )
        )

    charts = []
    for chart in model_answer.charts[:4]:
        points = []
        for point in chart.points[:8]:
            source_id = point.source_id if point.source_id in filtered_source_ids else None
            points.append(
                ReportChartPoint(
                    label=clean_text(point.label) or "Item",
                    value=max(0.0, float(point.value)),
                    source_id=source_id,
                )
            )
        if not points:
            continue
        provenance_source_ids = [source_id for source_id in chart.provenance_source_ids if source_id in filtered_source_ids]
        charts.append(
            ReportChart(
                title=clean_text(chart.title) or "Evidence chart",
                chart_type=clean_text(chart.chart_type) or "bar",
                summary=clean_text(chart.summary),
                points=points,
                provenance_source_ids=provenance_source_ids or filtered_source_ids[:2],
            )
        )

    answer = clean_text(model_answer.answer) or "A grounded report was generated from the retrieved local evidence."
    executive_summary = clean_text(model_answer.executive_summary) or answer
    composed_confidence = clamp_confidence((grounding_confidence * 0.55) + (model_answer.confidence * 0.45))

    if not sections:
        sections = [
            ReportSection(
                heading="Grounded Summary",
                body="The answer was composed from local clauses, equations, referenced definitions, tables, figures, and relationship edges with strict source filtering.",
            ),
        ]
    if not findings:
        findings = _build_default_findings(filtered_source_ids, source_snippets)
    if not charts:
        charts = _build_default_charts(filtered_source_ids, filtered_equation_ids, relevant_relations)

    report = _assemble_report(
        title=question,
        question=question,
        confidence=composed_confidence,
        executive_summary=executive_summary,
        sections=sections + _build_reference_sections(definitions, tables, figures),
        findings=findings,
        charts=charts,
        source_snippets=[snippet for snippet in source_snippets if snippet.id in filtered_source_ids],
        equation_records=[equation for equation in selected_equations if equation.id in filtered_equation_ids],
        clause_index=clause_index,
        definition_records=definitions,
        table_records=tables,
        figure_records=figures,
        coverage_note=(
            f"Balanced depth profile selected {len(filtered_source_ids)} clause sources, "
            f"{len(filtered_equation_ids)} equations, {len(definitions)} definitions, "
            f"{len(tables)} tables, {len(figures)} figures, and {len(relevant_relations)} relationship edges."
        ),
    )
    return answer, composed_confidence, filtered_source_ids, filtered_equation_ids, report


def _build_default_findings(source_ids: list[str], source_snippets: list[SourceSnippet]) -> list[ReportFinding]:
    snippet_map = {snippet.id: snippet for snippet in source_snippets}
    findings = []
    for source_id in source_ids[:4]:
        snippet = snippet_map.get(source_id)
        findings.append(
            ReportFinding(
                title=f"Evidence from {source_id}",
                insight=(snippet.excerpt[:220] + "...") if snippet and len(snippet.excerpt) > 220 else (snippet.excerpt if snippet else "No excerpt available."),
                claim_source_ids=[source_id],
            )
        )
    if findings:
        return findings
    return [ReportFinding(title="No grounded findings", insight="No source clauses were retained after filtering.", claim_source_ids=[])]


def _build_default_charts(
    source_ids: list[str],
    related_equation_ids: list[str],
    relevant_relations: list[RelationshipRecord],
) -> list[ReportChart]:
    relation_counter = Counter(relation.relation_type for relation in relevant_relations)
    points = [
        ReportChartPoint(label="Sources", value=float(len(source_ids))),
        ReportChartPoint(label="Equations", value=float(len(related_equation_ids))),
        ReportChartPoint(label="Relations", value=float(len(relevant_relations))),
    ]
    chart = ReportChart(
        title="Grounded Retrieval Coverage",
        chart_type="bar",
        summary="Count distribution across selected source clauses, linked equations, and relationship edges.",
        points=points,
        provenance_source_ids=source_ids[:2],
    )

    relation_points = [
        ReportChartPoint(label=relation_type.replace("_", " "), value=float(count))
        for relation_type, count in relation_counter.most_common(6)
    ]
    if relation_points:
        chart2 = ReportChart(
            title="Relationship Type Mix",
            chart_type="bar",
            summary="Top relationship classes present in the retrieved neighborhood.",
            points=relation_points,
            provenance_source_ids=source_ids[:2],
        )
        return [chart, chart2]
    return [chart]


def _build_deterministic_report(
    question: str,
    answer: str,
    confidence: float,
    intent: QueryIntent,
    source_snippets: list[SourceSnippet],
    equation_records: list[EquationRecord],
    relevant_relations: list[RelationshipRecord],
    clause_index: dict[str, ClauseRecord],
    definition_records: list[DefinitionRecord],
    table_records: list[TableRecord],
    figure_records: list[FigureRecord],
    coverage_note: str,
) -> QueryReport:
    source_preview = ", ".join(f"{snippet.id} (p.{snippet.page})" for snippet in source_snippets[:8]) or "No sources retained."
    equation_preview = ", ".join(equation.id for equation in equation_records[:8]) or "No equations retained."
    sections = [
        ReportSection(
            heading="Grounded Summary",
            body=answer,
        ),
        ReportSection(
            heading="Evidence Scope",
            body=(
                f"Intent: {intent.intent_type}. Retrieved {len(source_snippets)} clause source(s), "
                f"{len(equation_records)} equation(s), {len(definition_records)} definition(s), "
                f"{len(table_records)} table(s), {len(figure_records)} figure(s), and {len(relevant_relations)} relationship edge(s)."
            ),
        ),
        ReportSection(
            heading="Retrieval Verification",
            body=f"Top retained sources: {source_preview}",
        ),
        ReportSection(
            heading="Equation Inventory",
            body=f"Linked equation IDs: {equation_preview}",
        ),
    ]
    sections.extend(_build_reference_sections(definition_records, table_records, figure_records))
    findings = _build_default_findings([snippet.id for snippet in source_snippets], source_snippets)
    charts = _build_default_charts([snippet.id for snippet in source_snippets], [equation.id for equation in equation_records], relevant_relations)
    return _assemble_report(
        title=question,
        question=question,
        confidence=confidence,
        executive_summary=answer,
        sections=sections,
        findings=findings,
        charts=charts,
        source_snippets=source_snippets,
        equation_records=equation_records,
        clause_index=clause_index,
        definition_records=definition_records,
        table_records=table_records,
        figure_records=figure_records,
        coverage_note=coverage_note,
    )


def _assemble_report(
    title: str,
    question: str,
    confidence: float,
    executive_summary: str,
    sections: list[ReportSection],
    findings: list[ReportFinding],
    charts: list[ReportChart],
    source_snippets: list[SourceSnippet],
    equation_records: list[EquationRecord],
    clause_index: dict[str, ClauseRecord],
    definition_records: list[DefinitionRecord],
    table_records: list[TableRecord],
    figure_records: list[FigureRecord],
    coverage_note: str,
) -> QueryReport:
    citations = []
    for snippet in source_snippets:
        citations.append(
            ReportCitation(
                source_id=snippet.id,
                page=snippet.page,
                artifact_kind="clause",
                excerpt=snippet.excerpt[:420],
            )
        )

    equation_items = []
    for equation in equation_records:
        variables_summary = ", ".join(
            variable.symbol if not variable.name else f"{variable.symbol} = {variable.name}"
            for variable in equation.variables[:6]
        )
        equation_items.append(
            ReportEquationItem(
                equation_id=equation.id,
                equation_text=equation.equation_text,
                source_clause_id=equation.source_clause_id,
                page=equation.page_start,
                context_text=equation.context_text,
                variables_summary=variables_summary,
            )
        )

        clause = clause_index.get(equation.source_clause_id)
        citations.append(
            ReportCitation(
                source_id=equation.source_clause_id,
                page=clause.page_start if clause else equation.page_start,
                artifact_kind="equation",
                excerpt=equation.equation_text[:420],
            )
        )

    for definition in definition_records:
        citations.append(
            ReportCitation(
                source_id=definition.id,
                page=definition.page_start,
                artifact_kind="definition",
                excerpt=f"{definition.term}: {definition.definition_text[:380]}",
            )
        )

    for table in table_records:
        citations.append(
            ReportCitation(
                source_id=table.id,
                page=table.page_start,
                artifact_kind="table",
                excerpt=(table.caption or "Table") + ": " + table.table_markdown[:360],
            )
        )

    for figure in figure_records:
        citations.append(
            ReportCitation(
                source_id=figure.id,
                page=figure.page_start,
                artifact_kind="figure",
                excerpt=figure.caption or "Figure evidence linked to the retrieved clauses.",
            )
        )

    deduped_citations = _dedupe_citations(citations)
    return QueryReport(
        title=clean_text(title) or "Prompt report",
        question=question,
        generated_at_utc=datetime.now(timezone.utc).isoformat(),
        confidence=clamp_confidence(confidence),
        executive_summary=clean_text(executive_summary) or "No executive summary was generated.",
        sections=sections,
        findings=findings,
        equations=equation_items,
        charts=charts,
        citations=deduped_citations,
        coverage_note=clean_text(coverage_note),
    )


def _dedupe_citations(citations: list[ReportCitation]) -> list[ReportCitation]:
    seen = set()
    deduped = []
    for citation in citations:
        key = (citation.source_id, citation.page, citation.artifact_kind)
        if key in seen:
            continue
        seen.add(key)
        deduped.append(citation)
    return deduped[:36]



def _build_reference_sections(
    definition_records: list[DefinitionRecord],
    table_records: list[TableRecord],
    figure_records: list[FigureRecord],
) -> list[ReportSection]:
    sections: list[ReportSection] = []

    if definition_records:
        definition_lines = [
            f"{definition.term}: {clean_text(definition.definition_text)[:180]}"
            for definition in definition_records[:5]
        ]
        sections.append(
            ReportSection(
                heading="Referenced Definitions",
                body=" ".join(definition_lines),
            )
        )

    if table_records:
        table_lines = [
            f"{table.caption or table.id} (p.{table.page_start}): {clean_text(table.table_markdown)[:180]}"
            for table in table_records[:3]
        ]
        sections.append(
            ReportSection(
                heading="Referenced Tables",
                body=" ".join(table_lines),
            )
        )

    if figure_records:
        figure_lines = [
            f"{figure.caption or figure.id} (p.{figure.page_start})"
            for figure in figure_records[:4]
        ]
        sections.append(
            ReportSection(
                heading="Referenced Figures",
                body=" ".join(figure_lines),
            )
        )

    return sections


def _contains_non_english(text: str) -> bool:
    return bool(ARABIC_CHAR_PATTERN.search(text or ""))


def _report_contains_non_english(report: QueryReport) -> bool:
    if _contains_non_english(report.title) or _contains_non_english(report.executive_summary) or _contains_non_english(report.coverage_note):
        return True

    for section in report.sections:
        if _contains_non_english(section.heading) or _contains_non_english(section.body):
            return True

    for finding in report.findings:
        if _contains_non_english(finding.title) or _contains_non_english(finding.insight):
            return True

    for equation in report.equations:
        if _contains_non_english(equation.context_text):
            return True

    for chart in report.charts:
        if _contains_non_english(chart.title) or _contains_non_english(chart.summary):
            return True
        for point in chart.points:
            if _contains_non_english(point.label):
                return True

    for citation in report.citations:
        if _contains_non_english(citation.excerpt):
            return True

    return False


def _tokenize_for_match(text: str) -> set[str]:
    normalized = clean_text(text).lower()
    return {
        token
        for token in re.findall(r"[a-z0-9]{2,}", normalized)
        if token not in {"the", "and", "for", "with", "from", "that", "this", "into", "shall", "code"}
    }


def _token_overlap_ratio(question_tokens: set[str], source_tokens: set[str]) -> float:
    if not question_tokens or not source_tokens:
        return 0.0
    overlap = len(question_tokens.intersection(source_tokens))
    return overlap / max(len(question_tokens), 1)


def _run_keyword_search(path: Path, question: str, limit: int) -> list[tuple[str, float, int, str]]:
    if not path.exists():
        return []

    tokens = [token.strip("\"'():,.;!?") for token in clean_text(question).split() if len(token.strip("\"'():,.;!?")) > 1]
    if not tokens:
        return []
    terms = " OR ".join(f"\"{token}\"" for token in tokens)

    connection = sqlite3.connect(path)
    try:
        rows = connection.execute(
            "SELECT source_id, bm25(chunk_index) AS score, page, text "
            "FROM chunk_index WHERE chunk_index MATCH ? ORDER BY score LIMIT ?",
            (terms, limit),
        ).fetchall()
    finally:
        connection.close()

    return [(row[0], float(row[1]), int(row[2]), row[3]) for row in rows]




