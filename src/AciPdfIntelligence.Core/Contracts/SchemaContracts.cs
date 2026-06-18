using System.Text.Json.Serialization;

namespace AciPdfIntelligence.Core.Contracts;

public enum ModelProviderKind
{
    OpenAI,
    Anthropic,
    Ollama
}

public enum QueryStatus
{
    Ok,
    InsufficientEvidence
}

public static class PipelineCommands
{
    public const string Parse = "parse";
    public const string BuildRelations = "build-relations";
    public const string BuildVectors = "build-vectors";
    public const string Query = "query";
}

public sealed class BoundingBox
{
    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("x0")]
    public double X0 { get; set; }

    [JsonPropertyName("y0")]
    public double Y0 { get; set; }

    [JsonPropertyName("x1")]
    public double X1 { get; set; }

    [JsonPropertyName("y1")]
    public double Y1 { get; set; }
}

public sealed class HierarchyInfo
{
    [JsonPropertyName("chapter")]
    public string? Chapter { get; set; }

    [JsonPropertyName("section")]
    public string? Section { get; set; }

    [JsonPropertyName("subsection")]
    public string? Subsection { get; set; }

    [JsonPropertyName("clause_path")]
    public List<string> ClausePath { get; set; } = [];

    [JsonPropertyName("parent_id")]
    public string? ParentId { get; set; }
}

public sealed class ConfidenceInfo
{
    [JsonPropertyName("ocr")]
    public double Ocr { get; set; }

    [JsonPropertyName("parsing")]
    public double Parsing { get; set; }

    [JsonPropertyName("structure")]
    public double Structure { get; set; }

    [JsonPropertyName("overall")]
    public double Overall { get; set; }
}

public abstract class StructuredRecord
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("document_id")]
    public string DocumentId { get; set; } = string.Empty;

    [JsonPropertyName("object_type")]
    public string ObjectType { get; set; } = string.Empty;

    [JsonPropertyName("page_start")]
    public int PageStart { get; set; }

    [JsonPropertyName("page_end")]
    public int PageEnd { get; set; }

    [JsonPropertyName("hierarchy")]
    public HierarchyInfo Hierarchy { get; set; } = new();

    [JsonPropertyName("raw_text")]
    public string RawText { get; set; } = string.Empty;

    [JsonPropertyName("cleaned_text")]
    public string CleanedText { get; set; } = string.Empty;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en";

    [JsonPropertyName("source_bbox")]
    public BoundingBox SourceBoundingBox { get; set; } = new();

    [JsonPropertyName("confidence")]
    public ConfidenceInfo Confidence { get; set; } = new();
}

public sealed class ClauseRecord : StructuredRecord
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("clause_number")]
    public string? ClauseNumber { get; set; }

    [JsonPropertyName("referenced_clause_tokens")]
    public List<string> ReferencedClauseTokens { get; set; } = [];
}

public sealed class DefinitionRecord : StructuredRecord
{
    [JsonPropertyName("term")]
    public string Term { get; set; } = string.Empty;

    [JsonPropertyName("aliases")]
    public List<string> Aliases { get; set; } = [];

    [JsonPropertyName("definition_text")]
    public string DefinitionText { get; set; } = string.Empty;

    [JsonPropertyName("source_clause_id")]
    public string SourceClauseId { get; set; } = string.Empty;
}

public sealed class TableRecord : StructuredRecord
{
    [JsonPropertyName("caption")]
    public string? Caption { get; set; }

    [JsonPropertyName("headers")]
    public List<string> Headers { get; set; } = [];

    [JsonPropertyName("rows")]
    public List<List<string>> Rows { get; set; } = [];

    [JsonPropertyName("table_markdown")]
    public string TableMarkdown { get; set; } = string.Empty;

    [JsonPropertyName("source_clause_id")]
    public string SourceClauseId { get; set; } = string.Empty;
}

public sealed class FigureRecord : StructuredRecord
{
    [JsonPropertyName("caption")]
    public string? Caption { get; set; }

    [JsonPropertyName("image_path")]
    public string ImagePath { get; set; } = string.Empty;

    [JsonPropertyName("source_clause_id")]
    public string SourceClauseId { get; set; } = string.Empty;
}

public sealed class EquationVariable
{
    [JsonPropertyName("symbol")]
    public string Symbol { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("definition_id")]
    public string? DefinitionId { get; set; }

    [JsonPropertyName("unit")]
    public string? Unit { get; set; }

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }
}

public sealed class EquationRecord : StructuredRecord
{
    [JsonPropertyName("equation_text")]
    public string EquationText { get; set; } = string.Empty;

    [JsonPropertyName("latex")]
    public string? Latex { get; set; }

    [JsonPropertyName("variables")]
    public List<EquationVariable> Variables { get; set; } = [];

    [JsonPropertyName("context_text")]
    public string ContextText { get; set; } = string.Empty;

    [JsonPropertyName("source_clause_id")]
    public string SourceClauseId { get; set; } = string.Empty;
}

public sealed class ChunkRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("document_id")]
    public string DocumentId { get; set; } = string.Empty;

    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "clause";
}

public sealed class RelationshipRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonPropertyName("target_id")]
    public string TargetId { get; set; } = string.Empty;

    [JsonPropertyName("relation_type")]
    public string RelationType { get; set; } = string.Empty;

    [JsonPropertyName("evidence_text")]
    public string EvidenceText { get; set; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }
}

public sealed class PageInsightRecord
{
    [JsonPropertyName("page_number")]
    public int PageNumber { get; set; }

    [JsonPropertyName("coverage_percent")]
    public double CoveragePercent { get; set; }

    [JsonPropertyName("text_line_count")]
    public int TextLineCount { get; set; }

    [JsonPropertyName("clause_count")]
    public int ClauseCount { get; set; }

    [JsonPropertyName("definition_count")]
    public int DefinitionCount { get; set; }

    [JsonPropertyName("table_count")]
    public int TableCount { get; set; }

    [JsonPropertyName("figure_count")]
    public int FigureCount { get; set; }

    [JsonPropertyName("equation_count")]
    public int EquationCount { get; set; }

    [JsonPropertyName("average_confidence")]
    public double AverageConfidence { get; set; }

    [JsonPropertyName("kinds_present")]
    public List<string> KindsPresent { get; set; } = [];

    public int StructuredItemCount => ClauseCount + DefinitionCount + TableCount + FigureCount + EquationCount;

    public string KindsSummary => KindsPresent.Count == 0 ? "None" : string.Join(", ", KindsPresent);
}

public sealed class PdfUnitRecord
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("start_page")]
    public int StartPage { get; set; }

    [JsonPropertyName("end_page")]
    public int EndPage { get; set; }

    [JsonIgnore]
    public string DisplayLabel => $"{Title} (p. {StartPage}-{EndPage})";
}

public sealed class PdfInspectionRecord
{
    [JsonPropertyName("page_count")]
    public int PageCount { get; set; }

    [JsonPropertyName("units")]
    public List<PdfUnitRecord> Units { get; set; } = [];
}

public sealed class SourceSnippet
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("excerpt")]
    public string Excerpt { get; set; } = string.Empty;
}

public sealed class QueryIntentRecord
{
    [JsonPropertyName("intent_type")]
    public string IntentType { get; set; } = "general";

    [JsonPropertyName("retrieval_targets")]
    public List<string> RetrievalTargets { get; set; } = [];

    [JsonPropertyName("response_style")]
    public string ResponseStyle { get; set; } = "balanced";
}

public sealed class ReportSectionRecord
{
    [JsonPropertyName("heading")]
    public string Heading { get; set; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;
}

public sealed class ReportFindingRecord
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("insight")]
    public string Insight { get; set; } = string.Empty;

    [JsonPropertyName("claim_source_ids")]
    public List<string> ClaimSourceIds { get; set; } = [];
}

public sealed class ReportEquationRecord
{
    [JsonPropertyName("equation_id")]
    public string EquationId { get; set; } = string.Empty;

    [JsonPropertyName("equation_text")]
    public string EquationText { get; set; } = string.Empty;

    [JsonPropertyName("source_clause_id")]
    public string SourceClauseId { get; set; } = string.Empty;

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("context_text")]
    public string ContextText { get; set; } = string.Empty;

    [JsonPropertyName("variables_summary")]
    public string VariablesSummary { get; set; } = string.Empty;
}

public sealed class ReportChartPointRecord
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("value")]
    public double Value { get; set; }

    [JsonPropertyName("source_id")]
    public string? SourceId { get; set; }
}

public sealed class ReportChartRecord
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("chart_type")]
    public string ChartType { get; set; } = "bar";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("points")]
    public List<ReportChartPointRecord> Points { get; set; } = [];

    [JsonPropertyName("provenance_source_ids")]
    public List<string> ProvenanceSourceIds { get; set; } = [];
}

public sealed class ReportCitationRecord
{
    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("artifact_kind")]
    public string ArtifactKind { get; set; } = "clause";

    [JsonPropertyName("excerpt")]
    public string Excerpt { get; set; } = string.Empty;
}

public sealed class QueryReportRecord
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "Prompt report";

    [JsonPropertyName("question")]
    public string Question { get; set; } = string.Empty;

    [JsonPropertyName("generated_at_utc")]
    public string GeneratedAtUtc { get; set; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [JsonPropertyName("executive_summary")]
    public string ExecutiveSummary { get; set; } = string.Empty;

    [JsonPropertyName("sections")]
    public List<ReportSectionRecord> Sections { get; set; } = [];

    [JsonPropertyName("findings")]
    public List<ReportFindingRecord> Findings { get; set; } = [];

    [JsonPropertyName("equations")]
    public List<ReportEquationRecord> Equations { get; set; } = [];

    [JsonPropertyName("charts")]
    public List<ReportChartRecord> Charts { get; set; } = [];

    [JsonPropertyName("citations")]
    public List<ReportCitationRecord> Citations { get; set; } = [];

    [JsonPropertyName("coverage_note")]
    public string CoverageNote { get; set; } = string.Empty;
}

public sealed class QueryResponseRecord
{
    [JsonPropertyName("status")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public QueryStatus Status { get; set; } = QueryStatus.InsufficientEvidence;

    [JsonPropertyName("question")]
    public string Question { get; set; } = string.Empty;

    [JsonPropertyName("answer")]
    public string Answer { get; set; } = string.Empty;

    [JsonPropertyName("diagnostics")]
    public string Diagnostics { get; set; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double Confidence { get; set; }

    [JsonPropertyName("source_ids")]
    public List<string> SourceIds { get; set; } = [];

    [JsonPropertyName("sources")]
    public List<SourceSnippet> Sources { get; set; } = [];

    [JsonPropertyName("related_equation_ids")]
    public List<string> RelatedEquationIds { get; set; } = [];

    [JsonPropertyName("intent")]
    public QueryIntentRecord? Intent { get; set; }

    [JsonPropertyName("report")]
    public QueryReportRecord? Report { get; set; }
}

public sealed class ModelSelection
{
    [JsonPropertyName("provider")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ModelProviderKind Provider { get; set; } = ModelProviderKind.Ollama;

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;
}

public sealed class ProviderConfiguration
{
    [JsonPropertyName("base_url")]
    public string BaseUrl { get; set; } = string.Empty;

    [JsonPropertyName("api_key")]
    public string ApiKey { get; set; } = string.Empty;

    [JsonPropertyName("organization")]
    public string Organization { get; set; } = string.Empty;

    [JsonPropertyName("default_model")]
    public string DefaultModel { get; set; } = string.Empty;
}

public sealed class ProviderBag
{
    [JsonPropertyName("openai")]
    public ProviderConfiguration OpenAI { get; set; } = new();

    [JsonPropertyName("anthropic")]
    public ProviderConfiguration Anthropic { get; set; } = new();

    [JsonPropertyName("ollama")]
    public ProviderConfiguration Ollama { get; set; } = new();
}

public sealed class AppSettings
{
    [JsonPropertyName("python_executable")]
    public string PythonExecutable { get; set; } = "python";

    [JsonPropertyName("worker_directory")]
    public string WorkerDirectory { get; set; } = string.Empty;

    [JsonPropertyName("projects_root")]
    public string ProjectsRoot { get; set; } = string.Empty;

    [JsonPropertyName("english_only")]
    public bool EnglishOnly { get; set; } = true;

    [JsonPropertyName("parsing_model")]
    public ModelSelection ParsingModel { get; set; } = new() { Model = "llama3.2:latest" };

    [JsonPropertyName("query_model")]
    public ModelSelection QueryModel { get; set; } = new() { Model = "llama3.2:latest" };

    [JsonPropertyName("embedding_model")]
    public string EmbeddingModel { get; set; } = "mxbai-embed-large:latest";

    [JsonPropertyName("enable_parallel_embeddings")]
    public bool EnableParallelEmbeddings { get; set; }

    [JsonPropertyName("embedding_parallel_workers")]
    public int EmbeddingParallelWorkers { get; set; } = 3;

    [JsonPropertyName("providers")]
    public ProviderBag Providers { get; set; } = new();

    [JsonPropertyName("max_preview_items")]
    public int MaxPreviewItems { get; set; } = 200;

    [JsonPropertyName("max_query_results")]
    public int MaxQueryResults { get; set; } = 8;
}

public sealed class WorkerJobRequest
{
    [JsonPropertyName("command")]
    public string Command { get; set; } = string.Empty;

    [JsonPropertyName("project_directory")]
    public string ProjectDirectory { get; set; } = string.Empty;

    [JsonPropertyName("pdf_path")]
    public string? PdfPath { get; set; }

    [JsonPropertyName("document_id")]
    public string DocumentId { get; set; } = string.Empty;

    [JsonPropertyName("question")]
    public string? Question { get; set; }

    [JsonPropertyName("parse_from_page")]
    public int? ParseFromPage { get; set; }

    [JsonPropertyName("parse_to_page")]
    public int? ParseToPage { get; set; }

    [JsonPropertyName("max_results")]
    public int MaxResults { get; set; } = 8;

    [JsonPropertyName("english_only")]
    public bool EnglishOnly { get; set; } = true;

    [JsonPropertyName("parsing_model")]
    public ModelSelection ParsingModel { get; set; } = new();

    [JsonPropertyName("query_model")]
    public ModelSelection QueryModel { get; set; } = new();

    [JsonPropertyName("embedding_model")]
    public string EmbeddingModel { get; set; } = "mxbai-embed-large:latest";

    [JsonPropertyName("enable_parallel_embeddings")]
    public bool EnableParallelEmbeddings { get; set; }

    [JsonPropertyName("embedding_parallel_workers")]
    public int EmbeddingParallelWorkers { get; set; } = 3;

    [JsonPropertyName("providers")]
    public ProviderBag Providers { get; set; } = new();
}

public sealed class ProjectManifest
{
    [JsonPropertyName("schema_version")]
    public string SchemaVersion { get; set; } = "1.0";

    [JsonPropertyName("document_id")]
    public string DocumentId { get; set; } = string.Empty;

    [JsonPropertyName("project_directory")]
    public string ProjectDirectory { get; set; } = string.Empty;

    [JsonPropertyName("pdf_path")]
    public string PdfPath { get; set; } = string.Empty;

    [JsonPropertyName("pdf_page_count")]
    public int PdfPageCount { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "created";

    [JsonPropertyName("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("updated_at_utc")]
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("object_counts")]
    public Dictionary<string, int> ObjectCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public string DisplayLabel
    {
        get
        {
            var status = string.IsNullOrWhiteSpace(Status) ? "parsed" : Status.Trim();
            return string.IsNullOrWhiteSpace(DocumentId)
                ? status
                : $"{DocumentId} [{status}]";
        }
    }
}

public sealed class ProjectSnapshot
{
    public ProjectManifest? Manifest { get; init; }

    public IReadOnlyList<ClauseRecord> Clauses { get; init; } = [];

    public IReadOnlyList<DefinitionRecord> Definitions { get; init; } = [];

    public IReadOnlyList<TableRecord> Tables { get; init; } = [];

    public IReadOnlyList<FigureRecord> Figures { get; init; } = [];

    public IReadOnlyList<EquationRecord> Equations { get; init; } = [];

    public IReadOnlyList<RelationshipRecord> Relationships { get; init; } = [];

    public IReadOnlyList<PageInsightRecord> PageInsights { get; init; } = [];
}

public sealed class WorkerProgressEvent
{
    [JsonPropertyName("event_type")]
    public string EventType { get; set; } = "progress";

    [JsonPropertyName("stage")]
    public string Stage { get; set; } = string.Empty;

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("progress")]
    public double Progress { get; set; }

    [JsonPropertyName("is_error")]
    public bool IsError { get; set; }

    [JsonPropertyName("query_response")]
    public QueryResponseRecord? QueryResponse { get; set; }
}

public sealed class WorkerExecutionResult
{
    public int ExitCode { get; init; }

    public string StandardError { get; init; } = string.Empty;

    public QueryResponseRecord? QueryResponse { get; init; }
}




