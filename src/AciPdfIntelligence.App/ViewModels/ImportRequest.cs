using AciPdfIntelligence.Core.Contracts;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class ImportRequest
{
    public string PdfPath { get; set; } = string.Empty;

    public string ProjectsRoot { get; set; } = string.Empty;

    public bool EnglishOnly { get; set; } = true;

    public int? ParseFromPage { get; set; }

    public int? ParseToPage { get; set; }

    public bool EnableParallelEmbeddings { get; set; }

    public int EmbeddingParallelWorkers { get; set; } = 3;

    public ModelSelection ParsingModel { get; set; } = new();

    public ModelSelection QueryModel { get; set; } = new();
}
