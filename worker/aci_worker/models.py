from __future__ import annotations

from enum import Enum
from typing import Any, Optional

from pydantic import BaseModel, ConfigDict, Field


class StrictModel(BaseModel):
    model_config = ConfigDict(extra="forbid", populate_by_name=True)


class QueryStatus(str, Enum):
    OK = "ok"
    INSUFFICIENT_EVIDENCE = "insufficient_evidence"


class BoundingBox(StrictModel):
    page: int
    x0: float = 0.0
    y0: float = 0.0
    x1: float = 0.0
    y1: float = 0.0


class HierarchyInfo(StrictModel):
    chapter: Optional[str] = None
    section: Optional[str] = None
    subsection: Optional[str] = None
    clause_path: list[str] = Field(default_factory=list)
    parent_id: Optional[str] = None


class ConfidenceInfo(StrictModel):
    ocr: float = 0.0
    parsing: float = 0.0
    structure: float = 0.0
    overall: float = 0.0


class StructuredRecord(StrictModel):
    schema_version: str = "1.0"
    id: str
    document_id: str
    object_type: str
    page_start: int
    page_end: int
    hierarchy: HierarchyInfo
    raw_text: str
    cleaned_text: str
    language: str
    source_bbox: BoundingBox
    confidence: ConfidenceInfo


class ClauseRecord(StructuredRecord):
    title: Optional[str] = None
    clause_number: Optional[str] = None
    referenced_clause_tokens: list[str] = Field(default_factory=list)


class DefinitionRecord(StructuredRecord):
    term: str
    aliases: list[str] = Field(default_factory=list)
    definition_text: str
    source_clause_id: str


class TableRecord(StructuredRecord):
    caption: Optional[str] = None
    headers: list[str] = Field(default_factory=list)
    rows: list[list[str]] = Field(default_factory=list)
    table_markdown: str
    source_clause_id: str


class FigureRecord(StructuredRecord):
    caption: Optional[str] = None
    image_path: str
    source_clause_id: str


class EquationVariable(StrictModel):
    symbol: str
    name: str = ""
    definition_id: Optional[str] = None
    unit: Optional[str] = None
    confidence: float = 0.0


class EquationRecord(StructuredRecord):
    equation_text: str
    latex: Optional[str] = None
    variables: list[EquationVariable] = Field(default_factory=list)
    context_text: str
    source_clause_id: str


class ChunkRecord(StrictModel):
    id: str
    document_id: str
    source_id: str
    page: int
    text: str
    kind: str = "clause"


class RelationshipRecord(StrictModel):
    id: str
    source_id: str
    target_id: str
    relation_type: str
    evidence_text: str
    confidence: float


class PageInsightRecord(StrictModel):
    page_number: int
    coverage_percent: float
    text_line_count: int = 0
    clause_count: int = 0
    definition_count: int = 0
    table_count: int = 0
    figure_count: int = 0
    equation_count: int = 0
    average_confidence: float = 0.0
    kinds_present: list[str] = Field(default_factory=list)


class PageLineRecord(StrictModel):
    id: str
    document_id: str
    page_number: int
    line_number: int
    raw_text: str
    cleaned_text: str
    language: str = "en"
    line_kind: str = "text"
    confidence: float = 0.0
    source_clause_id: Optional[str] = None


class PdfUnitRecord(StrictModel):
    id: str
    title: str
    start_page: int
    end_page: int


class PdfInspectionRecord(StrictModel):
    page_count: int = 0
    units: list[PdfUnitRecord] = Field(default_factory=list)


class VectorRecord(StrictModel):
    id: str
    source_id: str
    page: int
    text: str
    embedding: list[float]


class SourceSnippet(StrictModel):
    id: str
    page: int
    excerpt: str


class QueryIntent(StrictModel):
    intent_type: str = "general"
    retrieval_targets: list[str] = Field(default_factory=list)
    response_style: str = "balanced"


class ReportSection(StrictModel):
    heading: str
    body: str


class ReportFinding(StrictModel):
    title: str
    insight: str
    claim_source_ids: list[str] = Field(default_factory=list)


class ReportEquationItem(StrictModel):
    equation_id: str
    equation_text: str
    source_clause_id: str
    page: int
    context_text: str = ""
    variables_summary: str = ""


class ReportChartPoint(StrictModel):
    label: str
    value: float
    source_id: Optional[str] = None


class ReportChart(StrictModel):
    title: str
    chart_type: str = "bar"
    summary: str = ""
    points: list[ReportChartPoint] = Field(default_factory=list)
    provenance_source_ids: list[str] = Field(default_factory=list)


class ReportCitation(StrictModel):
    source_id: str
    page: int
    artifact_kind: str = "clause"
    excerpt: str = ""


class QueryReport(StrictModel):
    title: str
    question: str
    generated_at_utc: str
    confidence: float
    executive_summary: str
    sections: list[ReportSection] = Field(default_factory=list)
    findings: list[ReportFinding] = Field(default_factory=list)
    equations: list[ReportEquationItem] = Field(default_factory=list)
    charts: list[ReportChart] = Field(default_factory=list)
    citations: list[ReportCitation] = Field(default_factory=list)
    coverage_note: str = ""


class QueryResponse(StrictModel):
    status: str
    question: str
    answer: str
    diagnostics: str = ""
    confidence: float
    source_ids: list[str] = Field(default_factory=list)
    sources: list[SourceSnippet] = Field(default_factory=list)
    related_equation_ids: list[str] = Field(default_factory=list)
    intent: Optional[QueryIntent] = None
    report: Optional[QueryReport] = None


class ProviderConfiguration(StrictModel):
    base_url: str = ""
    api_key: str = ""
    organization: str = ""
    default_model: str = ""


class ProviderBag(StrictModel):
    openai: ProviderConfiguration = Field(default_factory=ProviderConfiguration)
    anthropic: ProviderConfiguration = Field(default_factory=ProviderConfiguration)
    ollama: ProviderConfiguration = Field(default_factory=ProviderConfiguration)


class ModelSelection(StrictModel):
    provider: str = "Ollama"
    model: str = ""

    @property
    def provider_key(self) -> str:
        return (self.provider or "ollama").strip().lower()


class WorkerJobRequest(StrictModel):
    command: str
    project_directory: str
    pdf_path: Optional[str] = None
    document_id: str
    question: Optional[str] = None
    parse_from_page: Optional[int] = None
    parse_to_page: Optional[int] = None
    max_results: int = 8
    tesseract_path: str = ""
    english_only: bool = True
    parsing_model: ModelSelection = Field(default_factory=ModelSelection)
    query_model: ModelSelection = Field(default_factory=ModelSelection)
    embedding_model: str = "mxbai-embed-large:latest"
    enable_parallel_embeddings: bool = False
    embedding_parallel_workers: int = 3
    providers: ProviderBag = Field(default_factory=ProviderBag)


class ProjectManifest(StrictModel):
    schema_version: str = "1.0"
    document_id: str
    project_directory: str
    pdf_path: str
    pdf_page_count: int = 0
    status: str = "created"
    created_at_utc: str
    updated_at_utc: str
    object_counts: dict[str, int] = Field(default_factory=dict)


class ProgressEvent(StrictModel):
    event_type: str = "progress"
    stage: str
    message: str
    progress: float = 0.0
    is_error: bool = False
    query_response: Optional[QueryResponse] = None


class QueryModelAnswer(StrictModel):
    answer: str
    source_ids: list[str] = Field(default_factory=list)
    related_equation_ids: list[str] = Field(default_factory=list)
    confidence: float = 0.0


class ReportModelAnswer(StrictModel):
    answer: str
    executive_summary: str = ""
    sections: list[ReportSection] = Field(default_factory=list)
    findings: list[ReportFinding] = Field(default_factory=list)
    charts: list[ReportChart] = Field(default_factory=list)
    source_ids: list[str] = Field(default_factory=list)
    related_equation_ids: list[str] = Field(default_factory=list)
    confidence: float = 0.0


def coerce_query_status(status: str) -> str:
    normalized = (status or "").strip().lower()
    if normalized in {"ok", "grounded"}:
        return "Ok"
    return "InsufficientEvidence"


def as_progress(event_type: str, stage: str, message: str, progress: float = 0.0, is_error: bool = False,
                query_response: Optional[QueryResponse] = None) -> ProgressEvent:
    return ProgressEvent(
        event_type=event_type,
        stage=stage,
        message=message,
        progress=progress,
        is_error=is_error,
        query_response=query_response,
    )


def model_to_json(model: BaseModel) -> str:
    return model.model_dump_json(exclude_none=True)


def clamp_confidence(value: float) -> float:
    return max(0.0, min(1.0, round(value, 3)))


def serialize_for_prompt(value: Any) -> Any:
    if isinstance(value, BaseModel):
        return value.model_dump(mode="json")
    if isinstance(value, list):
        return [serialize_for_prompt(item) for item in value]
    if isinstance(value, dict):
        return {key: serialize_for_prompt(item) for key, item in value.items()}
    return value



