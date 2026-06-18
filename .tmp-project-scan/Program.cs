using System.Text.Json;
using AciPdfIntelligence.Core.Contracts;
using AciPdfIntelligence.Core.Services;

var settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AciPdfIntelligence", "settings.json");
var settings = JsonSerializer.Deserialize<AppSettings>(await File.ReadAllTextAsync(settingsPath));
Console.WriteLine($"SETTINGS_ROOT={settings?.ProjectsRoot}");
var service = new ProjectWorkspaceService();
try
{
    var projects = await service.ListProjectsAsync(settings?.ProjectsRoot ?? string.Empty);
    Console.WriteLine($"COUNT={projects.Count}");
    foreach (var project in projects)
    {
        Console.WriteLine($"{project.DocumentId} | {project.Status} | {project.ProjectDirectory}");
    }
}
catch (Exception ex)
{
    Console.WriteLine("EXCEPTION");
    Console.WriteLine(ex.ToString());
}
