using System.Text.Json;
using AciPdfIntelligence.Core.Contracts;
using AciPdfIntelligence.Core.Utilities;

namespace AciPdfIntelligence.Core.Services;

public sealed class SettingsService
{
    private readonly string _settingsFilePath;

    public SettingsService(string settingsFilePath, string workerDirectory, string projectsRoot)
    {
        _settingsFilePath = settingsFilePath;
        Current = CreateDefault(workerDirectory, projectsRoot);
    }

    public AppSettings Current { get; private set; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_settingsFilePath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsFilePath)!);
            await SaveAsync(Current, cancellationToken);
            return Current;
        }

        await using var stream = File.OpenRead(_settingsFilePath);
        var loaded = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonDefaults.Options, cancellationToken);
        Current = loaded ?? Current;
        return Current;
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsFilePath)!);
        await using var stream = File.Create(_settingsFilePath);
        await JsonSerializer.SerializeAsync(stream, settings, JsonDefaults.Options, cancellationToken);
        Current = settings;
    }

    private static AppSettings CreateDefault(string workerDirectory, string projectsRoot)
    {
        return new AppSettings
        {
            PythonExecutable = "python",
            WorkerDirectory = workerDirectory,
            ProjectsRoot = projectsRoot,
            EnglishOnly = true,
            ParsingModel = new ModelSelection
            {
                Provider = ModelProviderKind.Ollama,
                Model = "llama3.2:latest"
            },
            QueryModel = new ModelSelection
            {
                Provider = ModelProviderKind.Ollama,
                Model = "llama3.2:latest"
            },
            EmbeddingModel = "mxbai-embed-large:latest",
            EnableParallelEmbeddings = false,
            EmbeddingParallelWorkers = 3,
            Providers = new ProviderBag
            {
                OpenAI = new ProviderConfiguration
                {
                    BaseUrl = "https://api.openai.com/v1",
                    DefaultModel = "gpt-5-mini"
                },
                Anthropic = new ProviderConfiguration
                {
                    BaseUrl = "https://api.anthropic.com/v1",
                    DefaultModel = "claude-3-7-sonnet-latest"
                },
                Ollama = new ProviderConfiguration
                {
                    BaseUrl = "http://localhost:11434",
                    DefaultModel = "llama3.2:latest"
                }
            }
        };
    }
}
