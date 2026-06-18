using System.IO;
using System.Windows;
using AciPdfIntelligence.App.Services;
using AciPdfIntelligence.Core.Contracts;
using AciPdfIntelligence.Core.Services;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private const int ImportTabIndex = 0;
    private const int ProcessingTabIndex = 1;
    private const int ExplorerTabIndex = 2;
    private const int QueryTabIndex = 3;
    private const int SettingsTabIndex = 4;

    private readonly SettingsService _settingsService;
    private readonly ProjectWorkspaceService _projectWorkspaceService;
    private readonly WorkerProcessService _workerProcessService;
    private readonly WordReportExportService _wordReportExportService;
    private readonly OllamaModelCatalogService _ollamaModelCatalogService;
    private ProjectManifest? _currentManifest;
    private CancellationTokenSource? _pipelineCancellationTokenSource;
    private string _activeProjectLabel = "No project loaded";
    private int _selectedTabIndex = ImportTabIndex;

    public MainWindowViewModel(
        SettingsService settingsService,
        ProjectWorkspaceService projectWorkspaceService,
        WorkerProcessService workerProcessService,
        WordReportExportService wordReportExportService,
        OllamaModelCatalogService ollamaModelCatalogService)
    {
        _settingsService = settingsService;
        _projectWorkspaceService = projectWorkspaceService;
        _workerProcessService = workerProcessService;
        _wordReportExportService = wordReportExportService;
        _ollamaModelCatalogService = ollamaModelCatalogService;

        Processing = new ProcessingViewModel(CancelPipeline);
        Explorer = new ExplorerViewModel();
        Query = new QueryViewModel(RunQueryAsync, ExportReportAsync, OpenSource, ReportError);
        Import = new ImportViewModel(StartImportAsync, ListProjectsAsync, LoadExistingProjectAsync, InspectPdfAsync, ListLocalModelsAsync);
        Settings = new SettingsViewModel(SaveSettingsAsync, ApplySettings, ListLocalModelsAsync);
    }

    public ImportViewModel Import { get; }

    public ProcessingViewModel Processing { get; }

    public ExplorerViewModel Explorer { get; }

    public QueryViewModel Query { get; }

    public SettingsViewModel Settings { get; }

    public string ActiveProjectLabel
    {
        get => _activeProjectLabel;
        set => SetProperty(ref _activeProjectLabel, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public async Task InitializeAsync()
    {
        ApplySettings(_settingsService.Current);
        await Import.RefreshProjectsAsync();
    }

    private async Task StartImportAsync(ImportRequest request)
    {
        _pipelineCancellationTokenSource?.Dispose();
        _pipelineCancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = _pipelineCancellationTokenSource.Token;

        var settings = _settingsService.Current;
        settings.ProjectsRoot = string.IsNullOrWhiteSpace(request.ProjectsRoot)
            ? settings.ProjectsRoot
            : request.ProjectsRoot;
        settings.EnglishOnly = request.EnglishOnly;
        settings.EnableParallelEmbeddings = request.EnableParallelEmbeddings;
        settings.EmbeddingParallelWorkers = Math.Clamp(request.EmbeddingParallelWorkers <= 0 ? 3 : request.EmbeddingParallelWorkers, 2, 8);
        settings.ParsingModel = request.ParsingModel;
        settings.QueryModel = request.QueryModel;

        var manifest = await _projectWorkspaceService.CreateProjectAsync(request.PdfPath, settings.ProjectsRoot, cancellationToken);
        _currentManifest = manifest;
        ActiveProjectLabel = manifest.DocumentId;
        SelectedTabIndex = ProcessingTabIndex;
        Processing.BeginRun(manifest.ProjectDirectory);

        try
        {
            await ExecutePipelineCommandAsync(
                PipelineCommands.Parse,
                manifest,
                settings,
                cancellationToken,
                request.ParseFromPage,
                request.ParseToPage);
            await ExecutePipelineCommandAsync(PipelineCommands.BuildRelations, manifest, settings, cancellationToken);
            await ExecutePipelineCommandAsync(PipelineCommands.BuildVectors, manifest, settings, cancellationToken);

            manifest.Status = "ready";
            await _projectWorkspaceService.SaveManifestAsync(manifest, cancellationToken);

            var snapshot = await _projectWorkspaceService.LoadSnapshotAsync(manifest.ProjectDirectory, settings.MaxPreviewItems, cancellationToken);
            Explorer.Load(snapshot);
            Query.BindProject(snapshot);
            Processing.MarkComplete();
            SelectedTabIndex = QueryTabIndex;
        }
        catch (Exception ex)
        {
            manifest.Status = "failed";
            await _projectWorkspaceService.SaveManifestAsync(manifest, cancellationToken);
            ReportError("Import Pipeline", ex);
            throw new InvalidOperationException("Import failed. Open Processing and click 'Copy Error Details' to paste it here.", ex);
        }
    }

    private async Task<PdfInspectionRecord> InspectPdfAsync(string pdfPath)
    {
        return await _workerProcessService.InspectPdfAsync(_settingsService.Current, pdfPath);
    }

    private async Task<QueryResponseRecord> RunQueryAsync(string question)
    {
        if (_currentManifest is null)
        {
            return new QueryResponseRecord
            {
                Status = QueryStatus.InsufficientEvidence,
                Question = question,
                Answer = "No processed project is available yet.",
                Confidence = 0
            };
        }

        var settings = _settingsService.Current;
        var job = _projectWorkspaceService.BuildJob(_currentManifest, settings, PipelineCommands.Query, question);
        var result = await _workerProcessService.RunAsync(settings, job, progressEvent =>
        {
            Application.Current.Dispatcher.Invoke(() => Processing.ApplyProgress(progressEvent));
        });

        if (result.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(result.StandardError)
                ? Processing.ErrorDetails
                : result.StandardError;
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(details)
                ? "Query worker command failed."
                : details);
        }

        SelectedTabIndex = QueryTabIndex;
        return result.QueryResponse ?? new QueryResponseRecord
        {
            Status = QueryStatus.InsufficientEvidence,
            Question = question,
            Answer = "The worker did not return a grounded answer payload.",
            Confidence = 0
        };
    }

    private async Task ExecutePipelineCommandAsync(
        string command,
        ProjectManifest manifest,
        AppSettings settings,
        CancellationToken cancellationToken,
        int? parseFromPage = null,
        int? parseToPage = null)
    {
        manifest.Status = command;
        await _projectWorkspaceService.SaveManifestAsync(manifest, cancellationToken);

        var job = _projectWorkspaceService.BuildJob(manifest, settings, command, parseFromPage: parseFromPage, parseToPage: parseToPage);
        var result = await _workerProcessService.RunAsync(settings, job, progressEvent =>
        {
            Application.Current.Dispatcher.Invoke(() => Processing.ApplyProgress(progressEvent));
        }, cancellationToken);

        if (result.ExitCode != 0)
        {
            var details = string.IsNullOrWhiteSpace(result.StandardError)
                ? Processing.ErrorDetails
                : result.StandardError;
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(details)
                ? $"Worker command '{command}' failed."
                : details);
        }
    }

    private async Task SaveSettingsAsync(AppSettings settings)
    {
        await _settingsService.SaveAsync(settings);
    }

    private async Task<IReadOnlyList<ProjectManifest>> ListProjectsAsync(string projectsRoot)
    {
        var root = string.IsNullOrWhiteSpace(projectsRoot)
            ? _settingsService.Current.ProjectsRoot
            : projectsRoot;

        return await _projectWorkspaceService.ListProjectsAsync(root);
    }

    private async Task LoadExistingProjectAsync(ProjectManifest selectedProject)
    {
        var settings = _settingsService.Current;
        if (string.IsNullOrWhiteSpace(selectedProject.ProjectDirectory) || !Directory.Exists(selectedProject.ProjectDirectory))
        {
            throw new InvalidOperationException("The selected project directory does not exist anymore.");
        }

        _currentManifest = selectedProject;
        ActiveProjectLabel = selectedProject.DocumentId;
        SelectedTabIndex = ExplorerTabIndex;
        Processing.BeginRun(selectedProject.ProjectDirectory);

        var snapshot = await _projectWorkspaceService.LoadSnapshotAsync(selectedProject.ProjectDirectory, settings.MaxPreviewItems);
        _currentManifest = snapshot.Manifest ?? selectedProject;
        Explorer.Load(snapshot);
        Query.BindProject(snapshot);
        Processing.MarkComplete();
    }

    private async Task ExportReportAsync(QueryResponseRecord response, string outputPath)
    {
        await _wordReportExportService.ExportAsync(outputPath, _currentManifest, response);
    }

    private void ApplySettings(AppSettings settings)
    {
        Settings.Load(settings);
        Import.ApplyDefaults(settings);
        _ = Import.RefreshAvailableLocalModelsAsync();
        _ = Settings.RefreshAvailableLocalModelsAsync();
    }

    private async Task<IReadOnlyList<string>> ListLocalModelsAsync()
    {
        return await _ollamaModelCatalogService.ListModelsAsync(_settingsService.Current.Providers.Ollama.BaseUrl);
    }

    private async Task<IReadOnlyList<string>> ListLocalModelsAsync(string ollamaBaseUrl)
    {
        return await _ollamaModelCatalogService.ListModelsAsync(ollamaBaseUrl);
    }

    private void OpenSource(string sourceId)
    {
        Explorer.FocusSource(sourceId);
        SelectedTabIndex = ExplorerTabIndex;
    }

    private void CancelPipeline()
    {
        _pipelineCancellationTokenSource?.Cancel();
    }

    private void ReportError(string operation, Exception exception)
    {
        var summary = $"{operation} failed. Open Processing and click 'Copy Error Details' to paste it here.";
        var report = BuildErrorReport(operation, exception);
        Processing.MarkFailed(summary, report);
        SelectedTabIndex = ProcessingTabIndex;
        MessageBox.Show(
            $"{operation} failed.{Environment.NewLine}{Environment.NewLine}Open the Processing tab and click 'Copy Error Details', then paste it here.",
            $"{operation} Failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private string BuildErrorReport(string operation, Exception exception)
    {
        var workerDetails = string.IsNullOrWhiteSpace(Processing.ErrorDetails)
            ? "None captured."
            : Processing.ErrorDetails;

        return string.Join(Environment.NewLine, [
            "ACI Local PDF Intelligence Error Report",
            $"Operation: {operation}",
            $"Timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}",
            $"Current Stage: {Processing.Stage}",
            $"Active Project: {_currentManifest?.DocumentId ?? "N/A"}",
            $"Project Path: {_currentManifest?.ProjectDirectory ?? "N/A"}",
            string.Empty,
            "Worker / Pipeline Details:",
            workerDetails,
            string.Empty,
            "Application Exception:",
            exception.ToString()
        ]);
    }
}