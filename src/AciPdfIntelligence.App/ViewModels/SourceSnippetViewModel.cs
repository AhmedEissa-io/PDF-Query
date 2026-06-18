namespace AciPdfIntelligence.App.ViewModels;

public sealed class SourceSnippetViewModel
{
    public string Id { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public int Page { get; init; }

    public string RankLabel { get; init; } = string.Empty;

    public string Excerpt { get; init; } = string.Empty;
}
