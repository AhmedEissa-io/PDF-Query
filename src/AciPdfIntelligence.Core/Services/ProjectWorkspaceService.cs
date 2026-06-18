using System.Text.Json;
using AciPdfIntelligence.Core.Contracts;
using AciPdfIntelligence.Core.Utilities;

namespace AciPdfIntelligence.Core.Services;

public sealed class ProjectWorkspaceService
{
    public async Task<IReadOnlyList<ProjectManifest>> ListProjectsAsync(string projectsRoot, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectsRoot) || !Directory.Exists(projectsRoot))
        {
            return [];
        }

        var manifests = new List<ProjectManifest>();
        foreach (var directory in Directory.EnumerateDirectories(projectsRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var manifest = await LoadManifestAsync(directory, cancellationToken);
            if (manifest is null || !IsLoadableProject(manifest))
            {
                continue;
            }

            manifests.Add(manifest);
        }

        return manifests
            .OrderByDescending(GetProjectPriority)
            .ThenByDescending(item => item.UpdatedAtUtc)
            .ThenBy(item => item.DocumentId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<ProjectManifest?> LoadManifestAsync(string projectDirectory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
        {
            return null;
        }

        var manifestPath = Path.Combine(projectDirectory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        var fileInfo = new FileInfo(manifestPath);
        if (fileInfo.Length == 0)
        {
            return null;
        }

        try
        {
            await using var manifestStream = File.OpenRead(manifestPath);
            var manifest = await JsonSerializer.DeserializeAsync<ProjectManifest>(manifestStream, JsonDefaults.Options, cancellationToken);
            if (manifest is null)
            {
                return null;
            }

            manifest.ProjectDirectory = projectDirectory;
            return manifest;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public async Task<ProjectManifest> CreateProjectAsync(string pdfPath, string projectsRoot, CancellationToken cancellationToken = default)
    {
        var documentId = BuildDocumentId(pdfPath);
        var projectDirectory = Path.Combine(projectsRoot, documentId);

        Directory.CreateDirectory(projectDirectory);
        Directory.CreateDirectory(Path.Combine(projectDirectory, "json"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "markdown"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "markdown", "assets"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "vectors"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "graph"));
        Directory.CreateDirectory(Path.Combine(projectDirectory, "logs"));

        var manifest = new ProjectManifest
        {
            DocumentId = documentId,
            PdfPath = pdfPath,
            ProjectDirectory = projectDirectory,
            Status = "created",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        await SaveManifestAsync(manifest, cancellationToken);
        return manifest;
    }

    public async Task SaveManifestAsync(ProjectManifest manifest, CancellationToken cancellationToken = default)
    {
        manifest.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var manifestPath = Path.Combine(manifest.ProjectDirectory, "manifest.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);

        await using var stream = File.Create(manifestPath);
        await JsonSerializer.SerializeAsync(stream, manifest, JsonDefaults.Options, cancellationToken);
    }

    public async Task<ProjectSnapshot> LoadSnapshotAsync(string projectDirectory, int maxItemsPerType, CancellationToken cancellationToken = default)
    {
        var manifest = await LoadManifestAsync(projectDirectory, cancellationToken);
        var jsonDirectory = Path.Combine(projectDirectory, "json");
        return new ProjectSnapshot
        {
            Manifest = manifest,
            Clauses = await ReadJsonLinesAsync<ClauseRecord>(Path.Combine(jsonDirectory, "clauses.jsonl"), maxItemsPerType, cancellationToken),
            Definitions = await ReadJsonLinesAsync<DefinitionRecord>(Path.Combine(jsonDirectory, "definitions.jsonl"), maxItemsPerType, cancellationToken),
            Tables = await ReadJsonLinesAsync<TableRecord>(Path.Combine(jsonDirectory, "tables.jsonl"), maxItemsPerType, cancellationToken),
            Figures = await ReadJsonLinesAsync<FigureRecord>(Path.Combine(jsonDirectory, "figures.jsonl"), maxItemsPerType, cancellationToken),
            Equations = await ReadJsonLinesAsync<EquationRecord>(Path.Combine(jsonDirectory, "equations.jsonl"), maxItemsPerType, cancellationToken),
            Relationships = await ReadJsonLinesAsync<RelationshipRecord>(Path.Combine(jsonDirectory, "relations.jsonl"), maxItemsPerType, cancellationToken),
            PageInsights = await ReadJsonLinesAsync<PageInsightRecord>(Path.Combine(jsonDirectory, "page-insights.jsonl"), int.MaxValue, cancellationToken)
        };
    }

    public WorkerJobRequest BuildJob(ProjectManifest manifest, AppSettings settings, string command, string? question = null, int? parseFromPage = null, int? parseToPage = null)
    {
        return new WorkerJobRequest
        {
            Command = command,
            ProjectDirectory = manifest.ProjectDirectory,
            PdfPath = manifest.PdfPath,
            DocumentId = manifest.DocumentId,
            Question = question,
            ParseFromPage = parseFromPage,
            ParseToPage = parseToPage,
            EnglishOnly = settings.EnglishOnly,
            ParsingModel = settings.ParsingModel,
            QueryModel = settings.QueryModel,
            EmbeddingModel = settings.EmbeddingModel,
            EnableParallelEmbeddings = settings.EnableParallelEmbeddings,
            EmbeddingParallelWorkers = Math.Clamp(settings.EmbeddingParallelWorkers <= 0 ? 3 : settings.EmbeddingParallelWorkers, 2, 8),
            Providers = settings.Providers,
            MaxResults = settings.MaxQueryResults
        };
    }

    private static async Task<IReadOnlyList<T>> ReadJsonLinesAsync<T>(string path, int limit, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var items = new List<T>();
        using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream);

        while (!reader.EndOfStream && items.Count < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var item = JsonSerializer.Deserialize<T>(line, JsonDefaults.Options);
            if (item is not null)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private static bool IsLoadableProject(ProjectManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.DocumentId)
            || string.IsNullOrWhiteSpace(manifest.ProjectDirectory))
        {
            return false;
        }

        var jsonDirectory = Path.Combine(manifest.ProjectDirectory, "json");
        return File.Exists(Path.Combine(jsonDirectory, "clauses.jsonl"))
            && File.Exists(Path.Combine(jsonDirectory, "chunks.jsonl"));
    }

    private static int GetProjectPriority(ProjectManifest manifest)
    {
        var jsonDirectory = Path.Combine(manifest.ProjectDirectory, "json");
        var hasRelations = File.Exists(Path.Combine(jsonDirectory, "relations.jsonl"));
        var normalizedStatus = manifest.Status?.Trim().ToLowerInvariant() ?? string.Empty;

        if (normalizedStatus == "ready" && hasRelations)
        {
            return 3;
        }

        if (hasRelations)
        {
            return 2;
        }

        return 1;
    }

    private static string BuildDocumentId(string pdfPath)
    {
        var fileName = Path.GetFileNameWithoutExtension(pdfPath);
        var cleaned = new string(fileName
            .ToLowerInvariant()
            .Select(ch => char.IsLetterOrDigit(ch) ? ch : '-')
            .ToArray())
            .Trim('-');

        return $"{cleaned}-{DateTime.UtcNow:yyyyMMddHHmmss}";
    }
}