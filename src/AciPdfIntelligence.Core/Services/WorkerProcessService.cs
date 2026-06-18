using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AciPdfIntelligence.Core.Contracts;
using AciPdfIntelligence.Core.Utilities;

namespace AciPdfIntelligence.Core.Services;

public sealed class WorkerProcessService
{
    public async Task<WorkerExecutionResult> RunAsync(
        AppSettings settings,
        WorkerJobRequest job,
        Action<WorkerProgressEvent>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var jobFilePath = Path.Combine(job.ProjectDirectory, "logs", $"{job.Command}-{DateTime.UtcNow:yyyyMMddHHmmss}.job.json");
        Directory.CreateDirectory(Path.GetDirectoryName(jobFilePath)!);
        await File.WriteAllTextAsync(jobFilePath, JsonSerializer.Serialize(job, JsonDefaults.Options), cancellationToken);

        var pythonExecutable = ResolvePythonExecutable(settings.PythonExecutable, settings.WorkerDirectory);
        var localVenvPython = ResolveLocalVenvPython(settings.WorkerDirectory);
        var localVenvRoot = ResolveLocalVenvRoot(settings.WorkerDirectory);
        var externalPython = ResolveExternalPythonExecutable(settings.WorkerDirectory);
        var augmentedPythonPath = BuildAugmentedPythonPath(settings.WorkerDirectory);

        Process? process = null;
        try
        {
            process = StartWorkerProcess(pythonExecutable, job.Command, jobFilePath, settings.WorkerDirectory);
        }
        catch (Win32Exception ex)
        {
            process?.Dispose();

            try
            {
                if (ShouldRetryWithLocalVenv(ex, pythonExecutable, localVenvPython))
                {
                    process = StartWorkerProcess(localVenvPython!, job.Command, jobFilePath, settings.WorkerDirectory);
                }
                else if (ShouldRetryWithExternalPython(ex, pythonExecutable, externalPython, localVenvRoot))
                {
                    process = StartWorkerProcess(
                        externalPython!,
                        job.Command,
                        jobFilePath,
                        settings.WorkerDirectory,
                        augmentedPythonPath,
                        localVenvRoot);
                }
            }
            catch (Win32Exception retryEx)
            {
                ex = retryEx;
                process?.Dispose();
            }

            if (process is null)
            {
                throw new InvalidOperationException(
                    BuildPythonLaunchMessage(
                        settings.PythonExecutable,
                        pythonExecutable,
                        localVenvPython,
                        externalPython,
                        settings.WorkerDirectory,
                        ex),
                    ex);
            }
        }

        using (process)
        {
            var stderr = new StringBuilder();
            QueryResponseRecord? queryResponse = null;

            var stdoutTask = Task.Run(async () =>
            {
                while (!process.StandardOutput.EndOfStream)
                {
                    var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    WorkerProgressEvent progressEvent;
                    try
                    {
                        progressEvent = JsonSerializer.Deserialize<WorkerProgressEvent>(line, JsonDefaults.Options) ?? new WorkerProgressEvent
                        {
                            Stage = job.Command,
                            Message = line
                        };
                    }
                    catch
                    {
                        progressEvent = new WorkerProgressEvent
                        {
                            Stage = job.Command,
                            Message = line
                        };
                    }

                    if (progressEvent.QueryResponse is not null)
                    {
                        queryResponse = progressEvent.QueryResponse;
                    }

                    onProgress?.Invoke(progressEvent);
                }
            }, cancellationToken);

            var stderrTask = Task.Run(async () =>
            {
                while (!process.StandardError.EndOfStream)
                {
                    var line = await process.StandardError.ReadLineAsync(cancellationToken);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        stderr.AppendLine(line);
                    }
                }
            }, cancellationToken);

            using var cancellationRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            });

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken));

            return new WorkerExecutionResult
            {
                ExitCode = process.ExitCode,
                StandardError = stderr.ToString(),
                QueryResponse = queryResponse
            };
        }
    }

    public async Task<PdfInspectionRecord> InspectPdfAsync(
        AppSettings settings,
        string pdfPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath))
        {
            throw new InvalidOperationException("Select a valid PDF before scanning units.");
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), $"aci-pdf-inspect-{Guid.NewGuid():N}.py");
        try
        {
            await File.WriteAllTextAsync(scriptPath, InspectPdfScript, new UTF8Encoding(false), cancellationToken);
            var output = await RunPythonScriptAsync(settings, scriptPath, [pdfPath], cancellationToken);
            var inspection = JsonSerializer.Deserialize<PdfInspectionRecord>(output, JsonDefaults.Options);
            if (inspection is null)
            {
                throw new InvalidOperationException("PDF inspection returned an empty payload.");
            }

            return inspection;
        }
        finally
        {
            try
            {
                if (File.Exists(scriptPath))
                {
                    File.Delete(scriptPath);
                }
            }
            catch
            {
            }
        }
    }

    private static async Task<string> RunPythonScriptAsync(
        AppSettings settings,
        string scriptPath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var pythonExecutable = ResolvePythonExecutable(settings.PythonExecutable, settings.WorkerDirectory);
        var localVenvPython = ResolveLocalVenvPython(settings.WorkerDirectory);
        var localVenvRoot = ResolveLocalVenvRoot(settings.WorkerDirectory);
        var externalPython = ResolveExternalPythonExecutable(settings.WorkerDirectory);
        var augmentedPythonPath = BuildAugmentedPythonPath(settings.WorkerDirectory);

        Process? process = null;
        try
        {
            process = StartPythonScriptProcess(pythonExecutable, scriptPath, arguments, settings.WorkerDirectory);
        }
        catch (Win32Exception ex)
        {
            process?.Dispose();

            try
            {
                if (ShouldRetryWithLocalVenv(ex, pythonExecutable, localVenvPython))
                {
                    process = StartPythonScriptProcess(localVenvPython!, scriptPath, arguments, settings.WorkerDirectory);
                }
                else if (ShouldRetryWithExternalPython(ex, pythonExecutable, externalPython, localVenvRoot))
                {
                    process = StartPythonScriptProcess(
                        externalPython!,
                        scriptPath,
                        arguments,
                        settings.WorkerDirectory,
                        augmentedPythonPath,
                        localVenvRoot);
                }
            }
            catch (Win32Exception retryEx)
            {
                ex = retryEx;
                process?.Dispose();
            }

            if (process is null)
            {
                throw new InvalidOperationException(
                    BuildPythonLaunchMessage(
                        settings.PythonExecutable,
                        pythonExecutable,
                        localVenvPython,
                        externalPython,
                        settings.WorkerDirectory,
                        ex),
                    ex);
            }
        }

        using (process)
        {
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            var stdoutTask = Task.Run(async () =>
            {
                while (!process.StandardOutput.EndOfStream)
                {
                    var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
                    if (line is not null)
                    {
                        stdout.AppendLine(line);
                    }
                }
            }, cancellationToken);

            var stderrTask = Task.Run(async () =>
            {
                while (!process.StandardError.EndOfStream)
                {
                    var line = await process.StandardError.ReadLineAsync(cancellationToken);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        stderr.AppendLine(line);
                    }
                }
            }, cancellationToken);

            using var cancellationRegistration = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            });

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync(cancellationToken));

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr.ToString())
                    ? "PDF inspection failed."
                    : stderr.ToString().Trim());
            }

            return stdout.ToString().Trim();
        }
    }

    private static string ResolvePythonExecutable(string configuredValue, string workerDirectory)
    {
        if (IsUsablePythonPath(configuredValue))
        {
            return configuredValue.Trim().Trim('"');
        }

        var normalized = configuredValue?.Trim() ?? string.Empty;
        var isDefaultAlias = string.IsNullOrWhiteSpace(normalized)
            || string.Equals(normalized, "python", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "python.exe", StringComparison.OrdinalIgnoreCase);

        if (!isDefaultAlias)
        {
            return normalized;
        }

        var localVenvPython = ResolveLocalVenvPython(workerDirectory);
        if (IsUsablePythonPath(localVenvPython))
        {
            return localVenvPython!;
        }

        foreach (var candidate in EnumeratePythonCandidates())
        {
            if (IsUsablePythonPath(candidate))
            {
                return candidate;
            }
        }

        return string.IsNullOrWhiteSpace(configuredValue) ? "python" : configuredValue;
    }

    private static string? ResolveLocalVenvRoot(string workerDirectory)
    {
        if (string.IsNullOrWhiteSpace(workerDirectory))
        {
            return null;
        }

        var workerRoot = Path.GetFullPath(workerDirectory);
        var candidates = new[]
        {
            Path.Combine(workerRoot, ".worker-venv"),
            Path.Combine(Directory.GetParent(workerRoot)?.FullName ?? workerRoot, ".worker-venv"),
            Path.Combine(workerRoot, ".venv"),
            Path.Combine(Directory.GetParent(workerRoot)?.FullName ?? workerRoot, ".venv")
        };

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static string? ResolveLocalVenvPython(string workerDirectory)
    {
        var venvRoot = ResolveLocalVenvRoot(workerDirectory);
        if (string.IsNullOrWhiteSpace(venvRoot))
        {
            return null;
        }

        var pythonPath = Path.Combine(venvRoot, "Scripts", "python.exe");
        return IsUsablePythonPath(pythonPath) ? pythonPath : null;
    }

    private static bool ShouldRetryWithLocalVenv(Win32Exception exception, string attemptedPath, string? localVenvPath)
    {
        return exception.NativeErrorCode == 5
            && IsUsablePythonPath(localVenvPath)
            && !string.Equals(attemptedPath, localVenvPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldRetryWithExternalPython(Win32Exception exception, string attemptedPath, string? externalPythonPath, string? localVenvRoot)
    {
        if (exception.NativeErrorCode != 5 || !IsUsablePythonPath(externalPythonPath))
        {
            return false;
        }

        if (string.Equals(attemptedPath, externalPythonPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(localVenvRoot) || IsWorkspaceLocalPython(attemptedPath);
    }

    private static bool IsWorkspaceLocalPython(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Trim().Trim('"');
        return normalized.IndexOf(@"\.worker-venv\", StringComparison.OrdinalIgnoreCase) >= 0
            || normalized.IndexOf(@"\.venv\", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static string? ResolveExternalPythonExecutable(string workerDirectory)
    {
        var workerRoot = Path.GetFullPath(workerDirectory);
        var parentRoot = Directory.GetParent(workerRoot)?.FullName ?? workerRoot;
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new[]
        {
            Path.Combine(userProfile, ".rhinocode", "py39-rh8", "python.exe"),
            Path.Combine(userProfile, ".rhinocode", "py39-rh7", "python.exe"),
            Path.Combine(localAppData, "Programs", "Python", "Python39", "python.exe")
        }
        .Concat(EnumeratePythonCandidates());

        foreach (var candidate in candidates)
        {
            if (!IsUsablePythonPath(candidate))
            {
                continue;
            }

            var normalized = Path.GetFullPath(candidate);
            if (normalized.StartsWith(workerRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (normalized.StartsWith(parentRoot, StringComparison.OrdinalIgnoreCase) && IsWorkspaceLocalPython(normalized))
            {
                continue;
            }

            return normalized;
        }

        return null;
    }

    private static IReadOnlyList<string> BuildAugmentedPythonPath(string workerDirectory)
    {
        var workerRoot = Path.GetFullPath(workerDirectory);
        var parentRoot = Directory.GetParent(workerRoot)?.FullName ?? workerRoot;
        var candidates = new[]
        {
            workerRoot,
            Path.Combine(parentRoot, ".worker-venv", "Lib", "site-packages"),
            Path.Combine(workerRoot, ".worker-venv", "Lib", "site-packages"),
            Path.Combine(parentRoot, ".venv", "Lib", "site-packages"),
            Path.Combine(workerRoot, ".venv", "Lib", "site-packages")
        };

        return candidates
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Process StartWorkerProcess(
        string pythonExecutable,
        string command,
        string jobFilePath,
        string workerDirectory,
        IReadOnlyList<string>? pythonPathEntries = null,
        string? virtualEnvPath = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = pythonExecutable,
            Arguments = $"-m aci_worker {command} --job \"{jobFilePath}\"",
            WorkingDirectory = workerDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        ApplyPythonEnvironment(startInfo, pythonPathEntries, virtualEnvPath);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Start();
        return process;
    }

    private static Process StartPythonScriptProcess(
        string pythonExecutable,
        string scriptPath,
        IReadOnlyList<string> arguments,
        string workerDirectory,
        IReadOnlyList<string>? pythonPathEntries = null,
        string? virtualEnvPath = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = pythonExecutable,
            WorkingDirectory = workerDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        startInfo.ArgumentList.Add(scriptPath);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        ApplyPythonEnvironment(startInfo, pythonPathEntries, virtualEnvPath);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.Start();
        return process;
    }

    private static void ApplyPythonEnvironment(ProcessStartInfo startInfo, IReadOnlyList<string>? pythonPathEntries, string? virtualEnvPath)
    {
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        if (pythonPathEntries is { Count: > 0 })
        {
            var existingPythonPath = startInfo.Environment.TryGetValue("PYTHONPATH", out var currentPythonPath)
                ? currentPythonPath
                : null;
            var combinedPythonPath = string.Join(
                Path.PathSeparator,
                pythonPathEntries
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Concat(string.IsNullOrWhiteSpace(existingPythonPath) ? [] : [existingPythonPath!])
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            startInfo.Environment["PYTHONPATH"] = combinedPythonPath;
        }

        if (!string.IsNullOrWhiteSpace(virtualEnvPath))
        {
            startInfo.Environment["VIRTUAL_ENV"] = virtualEnvPath;
        }
    }

    private static IEnumerable<string> EnumeratePythonCandidates()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var yieldReturnList = new List<string>();

        void AddCandidate(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            if (seen.Add(candidate))
            {
                yieldReturnList.Add(candidate);
            }
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        AddCandidate(Path.Combine(localAppData, "Programs", "Python", "Python313", "python.exe"));
        AddCandidate(Path.Combine(localAppData, "Programs", "Python", "Python312", "python.exe"));
        AddCandidate(Path.Combine(localAppData, "Programs", "Python", "Python311", "python.exe"));
        AddCandidate(Path.Combine(localAppData, "Programs", "Python", "Python310", "python.exe"));
        AddCandidate(Path.Combine(programFiles, "Python313", "python.exe"));
        AddCandidate(Path.Combine(programFiles, "Python312", "python.exe"));
        AddCandidate(Path.Combine(programFiles, "Python311", "python.exe"));
        AddCandidate(Path.Combine(programFiles, "Python310", "python.exe"));
        AddCandidate(Path.Combine(userProfile, "AppData", "Local", "Programs", "Python", "Python313", "python.exe"));
        AddCandidate(Path.Combine(userProfile, "AppData", "Local", "Programs", "Python", "Python312", "python.exe"));
        AddCandidate(Path.Combine(userProfile, "AppData", "Local", "Programs", "Python", "Python311", "python.exe"));
        AddCandidate(Path.Combine(userProfile, "AppData", "Local", "Programs", "Python", "Python310", "python.exe"));
        AddCandidate(@"C:\Python313\python.exe");
        AddCandidate(@"C:\Python312\python.exe");
        AddCandidate(@"C:\Python311\python.exe");
        AddCandidate(@"C:\Python310\python.exe");

        return yieldReturnList;
    }

    private static bool IsUsablePythonPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = path.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(normalized))
        {
            return false;
        }

        if (!File.Exists(normalized))
        {
            return false;
        }

        return normalized.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static string BuildPythonLaunchMessage(
        string configuredValue,
        string attemptedValue,
        string? localVenvValue,
        string? externalPythonValue,
        string workerDirectory,
        Win32Exception exception)
    {
        return string.Join(Environment.NewLine, [
            "Python could not be launched for the worker pipeline.",
            $"Configured setting: {(string.IsNullOrWhiteSpace(configuredValue) ? "python" : configuredValue)}",
            $"Attempted executable: {attemptedValue}",
            $"Local venv fallback: {(string.IsNullOrWhiteSpace(localVenvValue) ? "Not found" : localVenvValue)}",
            $"External interpreter fallback: {(string.IsNullOrWhiteSpace(externalPythonValue) ? "Not found" : externalPythonValue)}",
            $"Worker directory: {workerDirectory}",
            $"Win32 error code: {exception.NativeErrorCode}",
            $"Launch error: {exception.Message}",
            "Open Settings and set 'Python Executable' to a real python.exe install, or keep the project-local .worker-venv available for fallback."
        ]);
    }

    private const string InspectPdfScript = """
import json
import re
import sys

import fitz

HEADING_PATTERN = re.compile(r"^(?P<number>\d+(?:\.\d+)*)\s*[-:.)]?\s*(?P<title>.+)?$")


def clean(text: str) -> str:
    return " ".join((text or "").split()).strip()


pdf_path = sys.argv[1]
document = fitz.open(pdf_path)
page_count = document.page_count
units = []

toc = document.get_toc(simple=True) or []
top_units = []
for level, title, page in toc:
    if page <= 0:
        continue
    if level == 1:
        top_units.append((clean(title) or f"Unit {len(top_units) + 1}", page))

if not top_units:
    for page_number in range(1, page_count + 1):
        page = document.load_page(page_number - 1)
        text = page.get_text("text")
        for raw_line in text.splitlines():
            line = clean(raw_line)
            if not line:
                continue
            match = HEADING_PATTERN.match(line)
            if not match:
                continue
            number = match.group("number")
            if "." in number:
                continue
            title = clean(match.group("title") or line)
            top_units.append((f"{number} {title}".strip(), page_number))
            break

if not top_units and page_count > 0:
    top_units.append(("Whole document", 1))

deduped_units = []
for title, start_page in sorted(top_units, key=lambda item: item[1]):
    if deduped_units and deduped_units[-1][1] == start_page:
        continue
    deduped_units.append((title, start_page))

for index, (title, start_page) in enumerate(deduped_units, start=1):
    next_start = deduped_units[index][1] if index < len(deduped_units) else (page_count + 1)
    end_page = max(start_page, next_start - 1)
    units.append({
        "id": f"U{index:03d}",
        "title": title or f"Unit {index}",
        "start_page": start_page,
        "end_page": end_page,
    })

print(json.dumps({"page_count": page_count, "units": units}, ensure_ascii=False))
""";
}