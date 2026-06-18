namespace AciPdfIntelligence.App.ViewModels;

public sealed class LogEntryViewModel
{
    public string Stage { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public bool IsError { get; init; }
}
