from aci_worker.models import QueryIntent, RelationshipRecord, ReportCitation, SourceSnippet
from aci_worker.query_pipeline import (
    _build_default_charts,
    _contains_non_english,
    _dedupe_citations,
    _heuristic_intent,
    _resolve_balanced_result_count,
    _sanitize_intent,
    _token_overlap_ratio,
    _tokenize_for_match,
)


def test_heuristic_intent_formula():
    intent = _heuristic_intent("What is the equation for nominal shear strength?")
    assert intent.intent_type == "formula"
    assert "equations" in intent.retrieval_targets


def test_balanced_depth_result_bounds():
    assert _resolve_balanced_result_count(1) == 10
    assert _resolve_balanced_result_count(12) == 12
    assert _resolve_balanced_result_count(40) == 12


def test_intent_sanitizer_enforces_defaults():
    parsed = QueryIntent(intent_type="unknown", retrieval_targets=["foo", "clauses"], response_style="invalid")
    fallback = QueryIntent(intent_type="comparison", retrieval_targets=["clauses", "relationships"], response_style="balanced")
    sanitized = _sanitize_intent(parsed, fallback)
    assert sanitized.intent_type == "comparison"
    assert sanitized.retrieval_targets == ["clauses"]
    assert sanitized.response_style == "balanced"


def test_english_guard_and_chart_builder():
    assert _contains_non_english("This is English only.") is False
    assert _contains_non_english("هذا اختبار.") is True

    relations = [
        RelationshipRecord(
            id="REL_00001",
            source_id="CL_1",
            target_id="EQ_1",
            relation_type="has_equation",
            evidence_text="Vn = Vc + Vs",
            confidence=0.9,
        ),
        RelationshipRecord(
            id="REL_00002",
            source_id="CL_1",
            target_id="DEF_1",
            relation_type="defines",
            evidence_text="term",
            confidence=0.8,
        ),
    ]
    charts = _build_default_charts(["CL_1"], ["EQ_1"], relations)
    assert len(charts) >= 1
    assert charts[0].points[0].label == "Sources"


def test_dedupe_citations_by_source_page_kind():
    deduped = _dedupe_citations(
        [
            ReportCitation(source_id="CL_1", page=5, artifact_kind="clause", excerpt="A"),
            ReportCitation(source_id="CL_1", page=5, artifact_kind="clause", excerpt="B"),
            ReportCitation(source_id="CL_1", page=5, artifact_kind="equation", excerpt="Eq"),
        ]
    )
    assert len(deduped) == 2
    assert {item.artifact_kind for item in deduped} == {"clause", "equation"}


def test_token_matching_ratio():
    question_tokens = _tokenize_for_match("calculate base shear for earthquake load")
    source_tokens = _tokenize_for_match("base shear is computed from seismic load combinations")
    ratio = _token_overlap_ratio(question_tokens, source_tokens)
    assert ratio > 0
