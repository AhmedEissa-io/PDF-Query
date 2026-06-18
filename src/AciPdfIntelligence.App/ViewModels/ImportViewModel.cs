using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using AciPdfIntelligence.App.Commands;
using AciPdfIntelligence.Core.Contracts;
using Microsoft.Win32;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class ImportViewModel : ObservableObject
{
    private readonly Func<ImportRequest, Task> _startImportAsync;
    private readonly Func<string, Task<IReadOnlyList<ProjectManifest>>> _listProjectsAsync;
    private readonly Func<ProjectManifest, Task> _loadProjectAsync;
    private readonly Func<string, Task<PdfInspectionRecord>> _inspectPdfAsync;
    private readonly Func<Task<IReadOnlyList<string>>> _listLocalModelsAsync;
    private string _pdfPath = string.Empty;
    private string _projectsRoot = string.Empty;
    private ModelProviderKind _selectedParsingProvider = ModelProviderKind.Ollama;
    private string _parsingModel = "llama3.2:latest";
    private ModelProviderKind _selectedQueryProvider = ModelProviderKind.Ollama;
    private string _queryModel = "llama3.2:latest";
    private string _localModelStatus = "Refresh to load available local Ollama models.";
    private string _existingProjectsSummary = "No reusable parsed projects loaded yet.";
    private string _existingProjectsPreview = "No reusable parsed projects loaded yet.";
    private ProjectManifest? _selectedExistingProject;
    private bool _englishOnly = true;
    private bool _enableParallelEmbeddings;
    private int _embeddingParallelWorkers = 3;
    private ParseSelectionMode _parseSelectionMode = ParseSelectionMode.FullDocument;
    private string _fromPage = "1";
    private string _toPage = string.Empty;
    private PdfUnitRecord? _selectedFromUnit;
    private PdfUnitRecord? _selectedToUnit;
    private string _pdfScanStatus = "Choose a PDF to detect page count and available units.";
    private int _detectedPageCount;
    private bool _isBusy;
    private string _status = "Select a PDF and start the local extraction pipeline.";

    public ImportViewModel(
        Func<ImportRequest, Task> startImportAsync,
        Func<string, Task<IReadOnlyList<ProjectManifest>>> listProjectsAsync,
        Func<ProjectManifest, Task> loadProjectAsync,
        Func<string, Task<PdfInspectionRecord>> inspectPdfAsync,
        Func<Task<IReadOnlyList<string>>> listLocalModelsAsync)
    {
        _startImportAsync = startImportAsync;
        _listProjectsAsync = listProjectsAsync;
        _loadProjectAsync = loadProjectAsync;
        _inspectPdfAsync = inspectPdfAsync;
        _listLocalModelsAsync = listLocalModelsAsync;
        ExistingProjects = new ObservableCollection<ProjectManifest>();
        AvailableUnits = new ObservableCollection<PdfUnitRecord>();
        AvailableLocalModels = new ObservableCollection<string>();
        ProviderOptions = Enum.GetValues<ModelProviderKind>();
        ParseSelectionModes = Enum.GetValues<ParseSelectionMode>();
        BrowsePdfCommand = new RelayCommand(BrowsePdf);
        InspectPdfCommand = new AsyncRelayCommand(InspectPdfAsync, CanInspectPdf);
        RefreshLocalModelsCommand = new AsyncRelayCommand(RefreshAvailableLocalModelsAsync, () => !IsBusy);
        StartImportCommand = new AsyncRelayCommand(StartImportAsync, CanStartImport);
        RefreshProjectsCommand = new AsyncRelayCommand(RefreshProjectsAsync, CanRefreshProjects);
        LoadSelectedProjectCommand = new AsyncRelayCommand(LoadSelectedProjectAsync, CanLoadSelectedProject);
    }

    public IEnumerable<ModelProviderKind> ProviderOptions { get; }

    public IEnumerable<ParseSelectionMode> ParseSelectionModes { get; }

    public ObservableCollection<ProjectManifest> ExistingProjects { get; }

    public ObservableCollection<PdfUnitRecord> AvailableUnits { get; }

    public ObservableCollection<string> AvailableLocalModels { get; }

    public IReadOnlyList<int> EmbeddingWorkerOptions { get; } = new[] { 2, 3, 4, 6, 8 };

    public RelayCommand BrowsePdfCommand { get; }

    public AsyncRelayCommand InspectPdfCommand { get; }

    public AsyncRelayCommand RefreshLocalModelsCommand { get; }

    public AsyncRelayCommand StartImportCommand { get; }

    public AsyncRelayCommand RefreshProjectsCommand { get; }

    public AsyncRelayCommand LoadSelectedProjectCommand { get; }

    public string PdfPath
    {
        get => _pdfPath;
        set
        {
            if (SetProperty(ref _pdfPath, value))
            {
                ResetPdfInspection();
                InspectPdfCommand.RaiseCanExecuteChanged();
                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ProjectsRoot
    {
        get => _projectsRoot;
        set
        {
            if (SetProperty(ref _projectsRoot, value))
            {
                RefreshProjectsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ModelProviderKind SelectedParsingProvider
    {
        get => _selectedParsingProvider;
        set => SetProperty(ref _selectedParsingProvider, value);
    }

    public string ParsingModel
    {
        get => _parsingModel;
        set => SetProperty(ref _parsingModel, value);
    }

    public ModelProviderKind SelectedQueryProvider
    {
        get => _selectedQueryProvider;
        set => SetProperty(ref _selectedQueryProvider, value);
    }

    public string QueryModel
    {
        get => _queryModel;
        set => SetProperty(ref _queryModel, value);
    }

    public string LocalModelStatus
    {
        get => _localModelStatus;
        set => SetProperty(ref _localModelStatus, value);
    }

    public string ExistingProjectsSummary
    {
        get => _existingProjectsSummary;
        set => SetProperty(ref _existingProjectsSummary, value);
    }

    public string ExistingProjectsPreview
    {
        get => _existingProjectsPreview;
        set => SetProperty(ref _existingProjectsPreview, value);
    }

    public ProjectManifest? SelectedExistingProject
    {
        get => _selectedExistingProject;
        set
        {
            if (SetProperty(ref _selectedExistingProject, value))
            {
                LoadSelectedProjectCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool EnglishOnly
    {
        get => _englishOnly;
        set => SetProperty(ref _englishOnly, value);
    }

    public bool EnableParallelEmbeddings
    {
        get => _enableParallelEmbeddings;
        set => SetProperty(ref _enableParallelEmbeddings, value);
    }

    public int EmbeddingParallelWorkers
    {
        get => _embeddingParallelWorkers;
        set => SetProperty(ref _embeddingParallelWorkers, Math.Clamp(value, 2, 8));
    }

    public ParseSelectionMode ParseSelectionMode
    {
        get => _parseSelectionMode;
        set
        {
            if (SetProperty(ref _parseSelectionMode, value))
            {
                OnPropertyChanged(nameof(IsFullDocumentMode));
                OnPropertyChanged(nameof(IsPageRangeMode));
                OnPropertyChanged(nameof(IsUnitRangeMode));
                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsFullDocumentMode => ParseSelectionMode == ParseSelectionMode.FullDocument;

    public bool IsPageRangeMode => ParseSelectionMode == ParseSelectionMode.PageRange;

    public bool IsUnitRangeMode => ParseSelectionMode == ParseSelectionMode.UnitRange;

    public string FromPage
    {
        get => _fromPage;
        set
        {
            if (SetProperty(ref _fromPage, value))
            {
                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ToPage
    {
        get => _toPage;
        set
        {
            if (SetProperty(ref _toPage, value))
            {
                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PdfUnitRecord? SelectedFromUnit
    {
        get => _selectedFromUnit;
        set
        {
            if (SetProperty(ref _selectedFromUnit, value))
            {
                if (_selectedToUnit is null && value is not null)
                {
                    SelectedToUnit = value;
                }

                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PdfUnitRecord? SelectedToUnit
    {
        get => _selectedToUnit;
        set
        {
            if (SetProperty(ref _selectedToUnit, value))
            {
                StartImportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string PdfScanStatus
    {
        get => _pdfScanStatus;
        set => SetProperty(ref _pdfScanStatus, value);
    }

    public int DetectedPageCount
    {
        get => _detectedPageCount;
        set => SetProperty(ref _detectedPageCount, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                InspectPdfCommand.RaiseCanExecuteChanged();
                RefreshLocalModelsCommand.RaiseCanExecuteChanged();
                StartImportCommand.RaiseCanExecuteChanged();
                RefreshProjectsCommand.RaiseCanExecuteChanged();
                LoadSelectedProjectCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public void ApplyDefaults(AppSettings settings)
    {
        ProjectsRoot = settings.ProjectsRoot;
        EnglishOnly = settings.EnglishOnly;
        SelectedParsingProvider = settings.ParsingModel.Provider;
        ParsingModel = settings.ParsingModel.Model;
        SelectedQueryProvider = settings.QueryModel.Provider;
        QueryModel = settings.QueryModel.Model;
        EnableParallelEmbeddings = settings.EnableParallelEmbeddings;
        EmbeddingParallelWorkers = Math.Clamp(settings.EmbeddingParallelWorkers <= 0 ? 3 : settings.EmbeddingParallelWorkers, 2, 8);
    }

    public async Task RefreshAvailableLocalModelsAsync()
    {
        LocalModelStatus = "Checking local Ollama models...";

        try
        {
            var models = await _listLocalModelsAsync();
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

    public async Task RefreshProjectsAsync()
    {
        IsBusy = true;
        Status = "Scanning existing parsed projects...";

        try
        {
            var projects = await _listProjectsAsync(ProjectsRoot);
            ReplaceItems(ExistingProjects, projects);
            SelectedExistingProject = ExistingProjects.FirstOrDefault();
            ExistingProjectsSummary = projects.Count == 0
                ? "No reusable parsed projects were found in Projects Root."
                : $"Found {projects.Count} reusable project(s). Select one below and click 'Load Selected'.";
            ExistingProjectsPreview = BuildProjectsPreview(projects);
            Status = projects.Count == 0
                ? "No existing projects found in Projects Root yet."
                : $"Found {projects.Count} existing project(s). Select one and click 'Load Selected'.";
        }
        catch (Exception ex)
        {
            ExistingProjectsSummary = "Failed to scan reusable parsed projects.";
            ExistingProjectsPreview = ExistingProjectsSummary;
            Status = string.IsNullOrWhiteSpace(ex.Message)
                ? "Failed to load existing projects."
                : ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanInspectPdf()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(PdfPath) && File.Exists(PdfPath);
    }

    private bool CanStartImport()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(PdfPath) && File.Exists(PdfPath) && TryResolveRequestedPageRange(out _, out _);
    }

    private bool CanRefreshProjects()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(ProjectsRoot);
    }

    private bool CanLoadSelectedProject()
    {
        return !IsBusy && SelectedExistingProject is not null;
    }

    private async Task StartImportAsync()
    {
        IsBusy = true;
        Status = "Launching parse, relationship, and vector stages...";
        var imported = false;

        try
        {
            TryResolveRequestedPageRange(out var parseFromPage, out var parseToPage);
            await _startImportAsync(new ImportRequest
            {
                PdfPath = PdfPath,
                ProjectsRoot = ProjectsRoot,
                EnglishOnly = EnglishOnly,
                ParseFromPage = parseFromPage,
                ParseToPage = parseToPage,
                EnableParallelEmbeddings = EnableParallelEmbeddings,
                EmbeddingParallelWorkers = Math.Clamp(EmbeddingParallelWorkers, 2, 8),
                ParsingModel = new ModelSelection
                {
                    Provider = SelectedParsingProvider,
                    Model = ParsingModel
                },
                QueryModel = new ModelSelection
                {
                    Provider = SelectedQueryProvider,
                    Model = QueryModel
                }
            });

            Status = "Import completed. Review structured data and query the project.";
            imported = true;
        }
        catch (Exception ex)
        {
            Status = string.IsNullOrWhiteSpace(ex.Message)
                ? "Import failed. Open Processing and click 'Copy Error Details' to paste it here."
                : ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        if (imported)
        {
            await RefreshProjectsAsync();
        }
    }

    private async Task InspectPdfAsync()
    {
        if (!File.Exists(PdfPath))
        {
            return;
        }

        IsBusy = true;
        PdfScanStatus = "Inspecting PDF pages and units...";
        try
        {
            var inspection = await _inspectPdfAsync(PdfPath);
            DetectedPageCount = inspection.PageCount;
            ReplaceItems(AvailableUnits, inspection.Units);
            FromPage = inspection.PageCount > 0 ? "1" : string.Empty;
            ToPage = inspection.PageCount > 0 ? inspection.PageCount.ToString() : string.Empty;
            SelectedFromUnit = AvailableUnits.FirstOrDefault();
            SelectedToUnit = AvailableUnits.LastOrDefault() ?? SelectedFromUnit;
            PdfScanStatus = inspection.Units.Count == 0
                ? $"Detected {inspection.PageCount} page(s). No units were found, so use page range mode."
                : $"Detected {inspection.PageCount} page(s) and {inspection.Units.Count} unit(s).";
            Status = "PDF structure inspected. Choose full document, page range, or unit range.";
        }
        catch (Exception ex)
        {
            ReplaceItems(AvailableUnits, []);
            DetectedPageCount = 0;
            SelectedFromUnit = null;
            SelectedToUnit = null;
            PdfScanStatus = string.IsNullOrWhiteSpace(ex.Message)
                ? "Failed to inspect PDF structure."
                : ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadSelectedProjectAsync()
    {
        if (SelectedExistingProject is null)
        {
            return;
        }

        IsBusy = true;
        Status = $"Loading reusable project '{SelectedExistingProject.DocumentId}'...";

        try
        {
            await _loadProjectAsync(SelectedExistingProject);
            Status = $"Loaded '{SelectedExistingProject.DocumentId}'. Explorer and Query are ready immediately.";
        }
        catch (Exception ex)
        {
            Status = string.IsNullOrWhiteSpace(ex.Message)
                ? "Failed to load selected project."
                : ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async void BrowsePdf(object? _)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "PDF files (*.pdf)|*.pdf",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            PdfPath = dialog.FileName;
            await InspectPdfAsync();
        }
    }

    private bool TryResolveRequestedPageRange(out int? parseFromPage, out int? parseToPage)
    {
        parseFromPage = null;
        parseToPage = null;

        if (IsFullDocumentMode)
        {
            return true;
        }

        if (IsPageRangeMode)
        {
            if (!int.TryParse(FromPage, out var fromPage) || !int.TryParse(ToPage, out var toPage))
            {
                return false;
            }

            if (fromPage <= 0 || toPage <= 0 || fromPage > toPage)
            {
                return false;
            }

            if (DetectedPageCount > 0 && toPage > DetectedPageCount)
            {
                return false;
            }

            parseFromPage = fromPage;
            parseToPage = toPage;
            return true;
        }

        if (SelectedFromUnit is null || SelectedToUnit is null)
        {
            return false;
        }

        if (SelectedFromUnit.StartPage > SelectedToUnit.StartPage)
        {
            return false;
        }

        parseFromPage = SelectedFromUnit.StartPage;
        parseToPage = SelectedToUnit.EndPage;
        return true;
    }

    private void ResetPdfInspection()
    {
        ReplaceItems(AvailableUnits, []);
        DetectedPageCount = 0;
        SelectedFromUnit = null;
        SelectedToUnit = null;
        FromPage = "1";
        ToPage = string.Empty;
        PdfScanStatus = string.IsNullOrWhiteSpace(PdfPath)
            ? "Choose a PDF to detect page count and available units."
            : "PDF changed. Inspect it to load page count and units.";
    }

    private static string BuildProjectsPreview(IReadOnlyList<ProjectManifest> projects)
    {
        if (projects.Count == 0)
        {
            return "No reusable parsed projects were found in Projects Root.";
        }

        var builder = new StringBuilder();
        for (var index = 0; index < projects.Count; index++)
        {
            var project = projects[index];
            var status = string.IsNullOrWhiteSpace(project.Status) ? "parsed" : project.Status.Trim();
            builder.Append(index + 1)
                .Append(". ")
                .Append(project.DocumentId)
                .Append(" [")
                .Append(status)
                .Append("]")
                .AppendLine();
        }

        return builder.ToString().TrimEnd();
    }

    private static void ReplaceItems<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }
}