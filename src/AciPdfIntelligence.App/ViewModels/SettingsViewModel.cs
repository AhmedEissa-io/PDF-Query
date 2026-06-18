using System.Collections.ObjectModel;
using AciPdfIntelligence.App.Commands;
using AciPdfIntelligence.Core.Contracts;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly Func<AppSettings, Task> _saveAsync;
    private readonly Action<AppSettings> _afterSave;
    private readonly Func<string, Task<IReadOnlyList<string>>> _listLocalModelsAsync;
    private string _pythonExecutable = "python";
    private string _workerDirectory = string.Empty;
    private string _projectsRoot = string.Empty;
    private bool _englishOnly = true;
    private ModelProviderKind _parsingProvider = ModelProviderKind.Ollama;
    private string _parsingModel = "llama3.2:latest";
    private ModelProviderKind _queryProvider = ModelProviderKind.Ollama;
    private string _queryModel = "llama3.2:latest";
    private string _embeddingModel = "mxbai-embed-large:latest";
    private int _maxPreviewItems = 200;
    private string _openAiBaseUrl = string.Empty;
    private string _openAiApiKey = string.Empty;
    private string _anthropicBaseUrl = string.Empty;
    private string _anthropicApiKey = string.Empty;
    private string _ollamaBaseUrl = "http://localhost:11434";
    private string _localModelStatus = "Refresh to load available local Ollama models.";
    private string _status = "Settings loaded from local storage.";

    public SettingsViewModel(
        Func<AppSettings, Task> saveAsync,
        Action<AppSettings> afterSave,
        Func<string, Task<IReadOnlyList<string>>> listLocalModelsAsync)
    {
        _saveAsync = saveAsync;
        _afterSave = afterSave;
        _listLocalModelsAsync = listLocalModelsAsync;
        AvailableLocalModels = new ObservableCollection<string>();
        ProviderOptions = Enum.GetValues<ModelProviderKind>();
        RefreshLocalModelsCommand = new AsyncRelayCommand(RefreshAvailableLocalModelsAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
    }

    public IEnumerable<ModelProviderKind> ProviderOptions { get; }

    public ObservableCollection<string> AvailableLocalModels { get; }

    public AsyncRelayCommand RefreshLocalModelsCommand { get; }

    public AsyncRelayCommand SaveCommand { get; }

    public string PythonExecutable
    {
        get => _pythonExecutable;
        set => SetProperty(ref _pythonExecutable, value);
    }

    public string WorkerDirectory
    {
        get => _workerDirectory;
        set => SetProperty(ref _workerDirectory, value);
    }

    public string ProjectsRoot
    {
        get => _projectsRoot;
        set => SetProperty(ref _projectsRoot, value);
    }

    public bool EnglishOnly
    {
        get => _englishOnly;
        set => SetProperty(ref _englishOnly, value);
    }

    public ModelProviderKind ParsingProvider
    {
        get => _parsingProvider;
        set => SetProperty(ref _parsingProvider, value);
    }

    public string ParsingModel
    {
        get => _parsingModel;
        set => SetProperty(ref _parsingModel, value);
    }

    public ModelProviderKind QueryProvider
    {
        get => _queryProvider;
        set => SetProperty(ref _queryProvider, value);
    }

    public string QueryModel
    {
        get => _queryModel;
        set => SetProperty(ref _queryModel, value);
    }

    public string EmbeddingModel
    {
        get => _embeddingModel;
        set => SetProperty(ref _embeddingModel, value);
    }

    public int MaxPreviewItems
    {
        get => _maxPreviewItems;
        set => SetProperty(ref _maxPreviewItems, value);
    }

    public string OpenAiBaseUrl
    {
        get => _openAiBaseUrl;
        set => SetProperty(ref _openAiBaseUrl, value);
    }

    public string OpenAiApiKey
    {
        get => _openAiApiKey;
        set => SetProperty(ref _openAiApiKey, value);
    }

    public string AnthropicBaseUrl
    {
        get => _anthropicBaseUrl;
        set => SetProperty(ref _anthropicBaseUrl, value);
    }

    public string AnthropicApiKey
    {
        get => _anthropicApiKey;
        set => SetProperty(ref _anthropicApiKey, value);
    }

    public string OllamaBaseUrl
    {
        get => _ollamaBaseUrl;
        set => SetProperty(ref _ollamaBaseUrl, value);
    }

    public string LocalModelStatus
    {
        get => _localModelStatus;
        set => SetProperty(ref _localModelStatus, value);
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public void Load(AppSettings settings)
    {
        PythonExecutable = settings.PythonExecutable;
        WorkerDirectory = settings.WorkerDirectory;
        ProjectsRoot = settings.ProjectsRoot;
        EnglishOnly = settings.EnglishOnly;
        ParsingProvider = settings.ParsingModel.Provider;
        ParsingModel = settings.ParsingModel.Model;
        QueryProvider = settings.QueryModel.Provider;
        QueryModel = settings.QueryModel.Model;
        EmbeddingModel = settings.EmbeddingModel;
        MaxPreviewItems = settings.MaxPreviewItems;
        OpenAiBaseUrl = settings.Providers.OpenAI.BaseUrl;
        OpenAiApiKey = settings.Providers.OpenAI.ApiKey;
        AnthropicBaseUrl = settings.Providers.Anthropic.BaseUrl;
        AnthropicApiKey = settings.Providers.Anthropic.ApiKey;
        OllamaBaseUrl = settings.Providers.Ollama.BaseUrl;
    }

    public async Task RefreshAvailableLocalModelsAsync()
    {
        LocalModelStatus = "Checking local Ollama models...";

        try
        {
            var models = await _listLocalModelsAsync(OllamaBaseUrl);
            ReplaceItems(AvailableLocalModels, models);
            LocalModelStatus = models.Count == 0
                ? "No local Ollama models were returned from /api/tags."
                : $"Loaded {models.Count} local Ollama model(s).";
        }
        catch (Exception ex)
        {
            ReplaceItems(AvailableLocalModels, []);
            LocalModelStatus = string.IsNullOrWhiteSpace(ex.Message)
                ? "Failed to load local Ollama models."
                : ex.Message;
        }
    }

    private async Task SaveAsync()
    {
        var settings = new AppSettings
        {
            PythonExecutable = PythonExecutable,
            WorkerDirectory = WorkerDirectory,
            ProjectsRoot = ProjectsRoot,
            EnglishOnly = EnglishOnly,
            ParsingModel = new ModelSelection
            {
                Provider = ParsingProvider,
                Model = ParsingModel
            },
            QueryModel = new ModelSelection
            {
                Provider = QueryProvider,
                Model = QueryModel
            },
            EmbeddingModel = EmbeddingModel,
            MaxPreviewItems = Math.Max(1, MaxPreviewItems),
            Providers = new ProviderBag
            {
                OpenAI = new ProviderConfiguration
                {
                    BaseUrl = OpenAiBaseUrl,
                    ApiKey = OpenAiApiKey
                },
                Anthropic = new ProviderConfiguration
                {
                    BaseUrl = AnthropicBaseUrl,
                    ApiKey = AnthropicApiKey
                },
                Ollama = new ProviderConfiguration
                {
                    BaseUrl = OllamaBaseUrl
                }
            }
        };

        await _saveAsync(settings);
        _afterSave(settings);
        Status = "Settings saved locally.";
    }

    private static void ReplaceItems(ObservableCollection<string> target, IReadOnlyList<string> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }
}