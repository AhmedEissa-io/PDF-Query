namespace AciPdfIntelligence.App.ViewModels;

public sealed class RelationshipReportItemViewModel
{
    public string SourceId { get; init; } = string.Empty;

    public string RelationType { get; init; } = string.Empty;

    public string TargetId { get; init; } = string.Empty;

    public string EvidenceText { get; init; } = string.Empty;

    public string ConfidenceLabel { get; init; } = string.Empty;
}
