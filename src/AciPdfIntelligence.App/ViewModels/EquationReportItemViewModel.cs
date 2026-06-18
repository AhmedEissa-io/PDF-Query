namespace AciPdfIntelligence.App.ViewModels;

public sealed class EquationReportItemViewModel
{
    public string Id { get; init; } = string.Empty;

    public string EquationText { get; init; } = string.Empty;

    public string SourceClauseId { get; init; } = string.Empty;

    public int Page { get; init; }

    public string VariablesSummary { get; init; } = string.Empty;

    public string ContextText { get; init; } = string.Empty;
}
