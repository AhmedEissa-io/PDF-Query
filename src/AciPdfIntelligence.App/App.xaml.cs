using System.IO;
using System.Windows;
using AciPdfIntelligence.App.Services;
using AciPdfIntelligence.App.ViewModels;
using AciPdfIntelligence.Core.Services;

namespace AciPdfIntelligence.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var solutionRoot = ResolveSolutionRoot(AppContext.BaseDirectory);
        var appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AciPdfIntelligence");
        var settingsPath = Path.Combine(appDataRoot, "settings.json");
        var projectsRoot = Path.Combine(appDataRoot, "projects");
        var workerDirectory = Path.Combine(solutionRoot, "worker");

        var settingsService = new SettingsService(settingsPath, workerDirectory, projectsRoot);
        await settingsService.LoadAsync();

        var projectWorkspaceService = new ProjectWorkspaceService();
        var workerProcessService = new WorkerProcessService();
        var wordReportExportService = new WordReportExportService();
        var ollamaModelCatalogService = new OllamaModelCatalogService();

        var viewModel = new MainWindowViewModel(settingsService, projectWorkspaceService, workerProcessService, wordReportExportService, ollamaModelCatalogService);
        await viewModel.InitializeAsync();

        var window = new MainWindow
        {
            DataContext = viewModel
        };

        MainWindow = window;
        window.Show();
    }

    private static string ResolveSolutionRoot(string startDirectory)
    {
        var directory = new DirectoryInfo(startDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AciPdfIntelligence.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}