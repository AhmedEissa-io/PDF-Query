using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using AciPdfIntelligence.App.Commands;
using AciPdfIntelligence.Core.Contracts;
using Microsoft.Win32;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class QueryViewModel : ObservableObject
{
    private readonly Func<string, Task<QueryResponseRecord>> _runQueryAsync;
    private readonly Func<QueryResponseRecord, string, Task> _exportReportAsync;
    private readonly Action<string> _openSource;
    private readonly Action<string, Exception> _reportError;
    private IReadOnlyDictionary<string, ClauseRecord> _clauseIndex = new Dictionary<string, ClauseRecord>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, EquationRecord> _equationIndex = new Dictionary<string, EquationRecord>(StringComparer.Ordinal);
    private IReadOnlyList<RelationshipRecord> _relationships = [];
    private ProjectManifest? _manifest;
    private QueryResponseRecord? _lastResponse;
    private string _question = string.Empty;
    private string _answer = "Ask a grounded question once a project has been processed.";
    private string _status = "Awaiting question";
    private double _confidence;
    private bool _isBusy;
    private bool _hasProject;
    private string _reportTitle = "Prompt report";
    private string _reportSummary = "A large report canvas will appear here after the first grounded query.";
    private string _reportContext = "Import a project, then ask a question to see sentences, evidence, equations, and relationship context.";
    private string _queryDiagnostics = "Run a query to see detailed synthesis diagnostics here.";
    private string _exportStatus = "No report exported yet.";

    public QueryViewModel(
        Func<string, Task<QueryResponseRecord>> runQueryAsync,
        Func<QueryResponseRecord, string, Task> exportReportAsync,
        Action<string> openSource,
        Action<string, Exception> reportError)
    {
        _runQueryAsync = runQueryAsync;
        _exportReportAsync = exportReportAsync;
        _openSource = openSource;
        _reportError = reportError;
        Sources = new ObservableCollection<SourceSnippetViewModel>();
        EvidenceBars = new ObservableCollection<ReportBarViewModel>();
        ContextBars = new ObservableCollection<ReportBarViewModel>();
        EquationCards = new ObservableCollection<EquationReportItemViewModel>();
        RelationshipCards = new ObservableCollection<RelationshipReportItemViewModel>();
        NarrativeSections = new ObservableCollection<ReportSectionViewModel>();
        Findings = new ObservableCollection<ReportFindingViewModel>();
        ChartCards = new ObservableCollection<ReportChartViewModel>();
        Citations = new ObservableCollection<ReportCitationViewModel>();
        AskCommand = new AsyncRelayCommand(AskAsync, CanAsk);
        ExportReportCommand = new AsyncRelayCommand(ExportReportAsync, CanExportReport);
        CopyDiagnosticsCommand = new RelayCommand(_ => CopyDiagnostics(), _ => !string.IsNullOrWhiteSpace(QueryDiagnostics));
        OpenSourceCommand = new RelayCommand(sourceId =>
        {
            if (sourceId is string id && !string.IsNullOrWhiteSpace(id))
            {
                _openSource(id);
            }
        });
    }

    public ObservableCollection<SourceSnippetViewModel> Sources { get; }

    public ObservableCollection<ReportBarViewModel> EvidenceBars { get; }

    public ObservableCollection<ReportBarViewModel> ContextBars { get; }

    public ObservableCollection<EquationReportItemViewModel> EquationCards { get; }

    public ObservableCollection<RelationshipReportItemViewModel> RelationshipCards { get; }

    public ObservableCollection<ReportSectionViewModel> NarrativeSections { get; }

    public ObservableCollection<ReportFindingViewModel> Findings { get; }

    public ObservableCollection<ReportChartViewModel> ChartCards { get; }

    public ObservableCollection<ReportCitationViewModel> Citations { get; }

    public AsyncRelayCommand AskCommand { get; }

    public AsyncRelayCommand ExportReportCommand { get; }

    public RelayCommand CopyDiagnosticsCommand { get; }

    public RelayCommand OpenSourceCommand { get; }

    public string Question
    {
        get => _question;
        set
        {
            if (SetProperty(ref _question, value))
            {
                AskCommand.RaiseCanExecuteChanged();
                ExportReportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Answer
    {
        get => _answer;
        set => SetProperty(ref _answer, value);
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public double Confidence
    {
        get => _confidence;
        set => SetProperty(ref _confidence, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                AskCommand.RaiseCanExecuteChanged();
                ExportReportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasProject
    {
        get => _hasProject;
        set
        {
            if (SetProperty(ref _hasProject, value))
            {
                AskCommand.RaiseCanExecuteChanged();
                ExportReportCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ReportTitle
    {
        get => _reportTitle;
        set => SetProperty(ref _reportTitle, value);
    }

    public string ReportSummary
    {
        get => _reportSummary;
        set => SetProperty(ref _reportSummary, value);
    }

    public string ReportContext
    {
        get => _reportContext;
        set => SetProperty(ref _reportContext, value);
    }

    public string QueryDiagnostics
    {
        get => _queryDiagnostics;
        set
        {
            if (SetProperty(ref _queryDiagnostics, value))
            {
                CopyDiagnosticsCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ExportStatus
    {
        get => _exportStatus;
        set => SetProperty(ref _exportStatus, value);
    }

    public void BindProject(ProjectSnapshot snapshot)
    {
        _manifest = snapshot.Manifest;
        _lastResponse = null;
        _clauseIndex = BuildUniqueDictionary(snapshot.Clauses, item => item.Id);
        _equationIndex = BuildUniqueDictionary(snapshot.Equations, item => item.Id);
        _relationships = snapshot.Relationships;

        HasProject = true;
        Status = "Project ready";
        Answer = "Grounded report generation is ready. Ask for clause lookup, equation lookup, or an engineering code question.";
        ReportTitle = snapshot.Manifest?.DocumentId ?? "Prompt report";
        ReportSummary = "The report canvas will assemble grounded sentences, equation cards, evidence bars, and relationship links for each prompt.";
        ReportContext = BuildManifestContext(snapshot.Manifest);
        QueryDiagnostics = "Project bound. Run a query to inspect grounded synthesis diagnostics.";
        ExportStatus = "No report exported yet.";

        ClearReportCollections();
        BuildProjectContextBars();
        ExportReportCommand.RaiseCanExecuteChanged();
    }

    private bool CanAsk()
    {
        return HasProject && !IsBusy && !string.IsNullOrWhiteSpace(Question);
    }

    private bool CanExportReport()
    {
        return HasProject && !IsBusy && _lastResponse?.Report is not null && _manifest is not null;
    }

    private async Task AskAsync()
    {
        IsBusy = true;
        Status = "Running hybrid retrieval and composing a grounded report...";

        try
        {
            var response = await _runQueryAsync(Question);
            _lastResponse = response;
            Answer = response.Answer;
            Confidence = response.Confidence;
            Status = response.Status == QueryStatus.Ok ? "Grounded report ready" : "Insufficient evidence";
            QueryDiagnostics = string.IsNullOrWhiteSpace(response.Diagnostics)
                ? "No detailed diagnostics were returned by the worker."
                : response.Diagnostics;

            var relevantRelationships = _relationships
                .Where(relation =>
                    response.SourceIds.Contains(relation.SourceId, StringComparer.Ordinal) ||
                    response.SourceIds.Contains(relation.TargetId, StringComparer.Ordinal) ||
                    response.RelatedEquationIds.Contains(relation.SourceId, StringComparer.Ordinal) ||
                    response.RelatedEquationIds.Contains(relation.TargetId, StringComparer.Ordinal))
                .OrderByDescending(relation => relation.Confidence)
                .ToList();

            BuildSourceCards(response);
            BuildEquationCards(response);
            BuildRelationshipCards(relevantRelationships);
            BuildEvidenceBars(response.Sources);
            BuildRelevantContextBars(response.RelatedEquationIds, relevantRelationships);
            ApplyStructuredReport(response, relevantRelationships);
            ExportStatus = "Report ready for export.";
        }
        catch (Exception ex)
        {
            _lastResponse = null;
            Confidence = 0;
            Status = "Query failed";
            Answer = "The query failed. Open the Processing tab and click 'Copy Error Details', then paste it here.";
            ReportTitle = "Prompt report";
            ReportSummary = "The report could not be generated because the query stage failed.";
            ReportContext = "Review the Processing tab for the full worker error report.";
            QueryDiagnostics = $"Query execution failed before a structured response was returned.{Environment.NewLine}{Environment.NewLine}{ex}";
            ExportStatus = "No report exported yet.";
            ClearReportCollections();
            _reportError("Query", ex);
        }
        finally
        {
            IsBusy = false;
            ExportReportCommand.RaiseCanExecuteChanged();
        }
    }

    private void BuildSourceCards(QueryResponseRecord response)
    {
        Sources.Clear();
        for (var index = 0; index < response.Sources.Count; index++)
        {
            var source = response.Sources[index];
            _clauseIndex.TryGetValue(source.Id, out var clause);
            Sources.Add(new SourceSnippetViewModel
            {
                Id = source.Id,
                Title = clause?.Title ?? clause?.ClauseNumber ?? "Supporting clause",
                Page = source.Page,
                RankLabel = $"Evidence {index + 1}",
                Excerpt = source.Excerpt
            });
        }
    }

    private void BuildEquationCards(QueryResponseRecord response)
    {
        EquationCards.Clear();
        foreach (var equationId in response.RelatedEquationIds)
        {
            if (!_equationIndex.TryGetValue(equationId, out var equation))
            {
                continue;
            }

            var variableNames = equation.Variables
                .Select(variable => string.IsNullOrWhiteSpace(variable.Name) ? variable.Symbol : $"{variable.Symbol} = {variable.Name}")
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .ToList();

            EquationCards.Add(new EquationReportItemViewModel
            {
                Id = equation.Id,
                EquationText = equation.EquationText,
                SourceClauseId = equation.SourceClauseId,
                Page = equation.PageStart,
                VariablesSummary = variableNames.Count == 0
                    ? "No linked variables yet."
                    : string.Join(", ", variableNames),
                ContextText = string.IsNullOrWhiteSpace(equation.ContextText)
                    ? "No local context was stored for this equation."
                    : equation.ContextText
            });
        }
    }

    private void BuildRelationshipCards(IReadOnlyList<RelationshipRecord> relevantRelationships)
    {
        RelationshipCards.Clear();
        foreach (var relation in relevantRelationships.Take(8))
        {
            RelationshipCards.Add(new RelationshipReportItemViewModel
            {
                SourceId = relation.SourceId,
                RelationType = relation.RelationType.Replace("-", " "),
                TargetId = relation.TargetId,
                EvidenceText = relation.EvidenceText,
                ConfidenceLabel = $"{relation.Confidence:P0}"
            });
        }
    }

    private void BuildEvidenceBars(IReadOnlyList<SourceSnippet> sources)
    {
        EvidenceBars.Clear();
        if (sources.Count == 0)
        {
            return;
        }

        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            var relativeStrength = Math.Max(0.35, 1.0 - (index * 0.15));
            EvidenceBars.Add(new ReportBarViewModel
            {
                Label = $"{source.Id}  |  p.{source.Page}",
                Value = $"{relativeStrength:P0}",
                BarWidth = 70 + (250 * relativeStrength)
            });
        }
    }

    private void BuildRelevantContextBars(IReadOnlyList<string> equationIds, IReadOnlyList<RelationshipRecord> relevantRelationships)
    {
        ContextBars.Clear();

        var values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Equations"] = equationIds.Count,
            ["Definitions"] = relevantRelationships.Count(relation => string.Equals(relation.RelationType, "defines", StringComparison.OrdinalIgnoreCase)),
            ["Tables"] = relevantRelationships.Count(relation => string.Equals(relation.RelationType, "has_table", StringComparison.OrdinalIgnoreCase)),
            ["Figures"] = relevantRelationships.Count(relation => string.Equals(relation.RelationType, "has_figure", StringComparison.OrdinalIgnoreCase)),
            ["Cross References"] = relevantRelationships.Count(relation => string.Equals(relation.RelationType, "references", StringComparison.OrdinalIgnoreCase))
        };

        var max = Math.Max(values.Values.Max(), 1);
        foreach (var entry in values.Where(item => item.Value > 0))
        {
            var ratio = entry.Value / (double)max;
            ContextBars.Add(new ReportBarViewModel
            {
                Label = entry.Key,
                Value = entry.Value.ToString(),
                BarWidth = 80 + (240 * ratio)
            });
        }

        if (ContextBars.Count == 0)
        {
            BuildProjectContextBars();
        }
    }

    private void BuildProjectContextBars()
    {
        ContextBars.Clear();
        if (_manifest?.ObjectCounts is null || _manifest.ObjectCounts.Count == 0)
        {
            return;
        }

        var prioritized = new[]
        {
            "clauses",
            "definitions",
            "tables",
            "figures",
            "equations",
            "relations",
            "vectors"
        };

        var entries = prioritized
            .Where(key => _manifest.ObjectCounts.ContainsKey(key))
            .Select(key => new KeyValuePair<string, int>(key, _manifest.ObjectCounts[key]))
            .Where(item => item.Value > 0)
            .ToList();

        if (entries.Count == 0)
        {
            return;
        }

        var max = Math.Max(entries.Max(item => item.Value), 1);
        foreach (var entry in entries)
        {
            ContextBars.Add(new ReportBarViewModel
            {
                Label = char.ToUpperInvariant(entry.Key[0]) + entry.Key[1..],
                Value = entry.Value.ToString(),
                BarWidth = 80 + (240 * (entry.Value / (double)max))
            });
        }
    }

    private string BuildReportSummary(QueryResponseRecord response, IReadOnlyList<RelationshipRecord> relevantRelationships)
    {
        var pageCount = response.Sources.Select(source => source.Page).Distinct().Count();
        return $"{response.Sources.Count} grounded source clauses across {pageCount} page(s), {response.RelatedEquationIds.Count} linked equation(s), and {relevantRelationships.Count} relationship edge(s) were used to shape this answer.";
    }

    private string BuildReportContext(QueryResponseRecord response, IReadOnlyList<RelationshipRecord> relevantRelationships)
    {
        var relationLabels = relevantRelationships
            .Select(relation => relation.RelationType.Replace("-", " "))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();

        var contextLead = BuildManifestContext(_manifest);
        if (relationLabels.Count == 0)
        {
            return contextLead;
        }

        return $"{contextLead} This prompt is touching: {string.Join(", ", relationLabels)}.";
    }

    private void ApplyStructuredReport(QueryResponseRecord response, IReadOnlyList<RelationshipRecord> relevantRelationships)
    {
        if (response.Report is null)
        {
            ReportTitle = string.IsNullOrWhiteSpace(response.Question) ? "Prompt report" : response.Question.Trim();
            ReportSummary = BuildReportSummary(response, relevantRelationships);
            ReportContext = BuildReportContext(response, relevantRelationships);
            NarrativeSections.Clear();
            Findings.Clear();
            ChartCards.Clear();
            Citations.Clear();
            return;
        }

        var report = response.Report;
        ReportTitle = string.IsNullOrWhiteSpace(report.Title) ? "Prompt report" : report.Title.Trim();
        ReportSummary = string.IsNullOrWhiteSpace(report.ExecutiveSummary)
            ? BuildReportSummary(response, relevantRelationships)
            : report.ExecutiveSummary.Trim();
        ReportContext = string.IsNullOrWhiteSpace(report.CoverageNote)
            ? BuildReportContext(response, relevantRelationships)
            : report.CoverageNote.Trim();

        ReplaceItems(NarrativeSections, report.Sections.Select(section => new ReportSectionViewModel
        {
            Heading = string.IsNullOrWhiteSpace(section.Heading) ? "Section" : section.Heading,
            Body = section.Body
        }).ToList());

        ReplaceItems(Findings, report.Findings.Select(finding => new ReportFindingViewModel
        {
            Title = string.IsNullOrWhiteSpace(finding.Title) ? "Finding" : finding.Title,
            Insight = finding.Insight,
            EvidenceLabel = finding.ClaimSourceIds.Count == 0
                ? "No explicit source IDs"
                : $"Sources: {string.Join(", ", finding.ClaimSourceIds)}"
        }).ToList());

        ReplaceItems(ChartCards, report.Charts.Select(chart => new ReportChartViewModel
        {
            Title = string.IsNullOrWhiteSpace(chart.Title) ? "Chart" : chart.Title,
            ChartType = string.IsNullOrWhiteSpace(chart.ChartType) ? "bar" : chart.ChartType,
            Summary = chart.Summary,
            PointsSummary = chart.Points.Count == 0
                ? "No chart points"
                : string.Join(" | ", chart.Points.Select(point => $"{point.Label}: {point.Value:0.###}")),
            ProvenanceSummary = chart.ProvenanceSourceIds.Count == 0
                ? "No provenance IDs"
                : $"Provenance: {string.Join(", ", chart.ProvenanceSourceIds)}"
        }).ToList());

        ReplaceItems(Citations, report.Citations.Select(citation => new ReportCitationViewModel
        {
            CitationLabel = $"{citation.SourceId} | p.{citation.Page} | {citation.ArtifactKind}",
            Excerpt = citation.Excerpt
        }).ToList());
    }

    private void CopyDiagnostics()
    {
        if (string.IsNullOrWhiteSpace(QueryDiagnostics))
        {
            return;
        }

        Clipboard.SetText(QueryDiagnostics);
        Status = "Query diagnostics copied to clipboard";
    }

    private async Task ExportReportAsync()
    {
        if (_lastResponse?.Report is null || _manifest is null)
        {
            return;
        }

        var reportsDirectory = Path.Combine(_manifest.ProjectDirectory, "reports");
        Directory.CreateDirectory(reportsDirectory);
        var safeTitle = SanitizeFileName(_lastResponse.Report.Title);
        var suggestedFile = $"{safeTitle}-{DateTime.Now:yyyyMMdd-HHmmss}.docx";

        var dialog = new SaveFileDialog
        {
            Filter = "Word Document (*.docx)|*.docx",
            DefaultExt = ".docx",
            AddExtension = true,
            InitialDirectory = reportsDirectory,
            FileName = suggestedFile
        };

        if (dialog.ShowDialog() != true)
        {
            ExportStatus = "Word export cancelled.";
            return;
        }

        IsBusy = true;
        ExportStatus = "Exporting Word report...";
        try
        {
            await _exportReportAsync(_lastResponse, dialog.FileName);
            ExportStatus = $"Word report exported: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            ExportStatus = "Word report export failed. Check Processing for details.";
            _reportError("Export Report", ex);
        }
        finally
        {
            IsBusy = false;
            ExportReportCommand.RaiseCanExecuteChanged();
        }
    }

    private static string SanitizeFileName(string title)
    {
        var fallback = "prompt-report";
        if (string.IsNullOrWhiteSpace(title))
        {
            return fallback;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var chars = title
            .Trim()
            .Select(ch => invalidChars.Contains(ch) ? '-' : ch)
            .ToArray();
        var sanitized = new string(chars).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }

    private static string BuildManifestContext(ProjectManifest? manifest)
    {
        if (manifest?.ObjectCounts is null || manifest.ObjectCounts.Count == 0)
        {
            return "The current project is ready, but artifact counts are not available yet.";
        }

        var summary = string.Join(
            ", ",
            manifest.ObjectCounts
                .OrderByDescending(item => item.Value)
                .Take(5)
                .Select(item => $"{item.Value} {item.Key}"));

        var pagePart = manifest.PdfPageCount > 0 ? $"{manifest.PdfPageCount} pages, " : string.Empty;
        return $"Current project inventory: {pagePart}{summary}.";
    }

    private static IReadOnlyDictionary<string, T> BuildUniqueDictionary<T>(IEnumerable<T> items, Func<T, string> keySelector)
    {
        return items
            .Where(item => !string.IsNullOrWhiteSpace(keySelector(item)))
            .GroupBy(keySelector, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
    }

    private void ClearReportCollections()
    {
        Sources.Clear();
        EvidenceBars.Clear();
        ContextBars.Clear();
        EquationCards.Clear();
        RelationshipCards.Clear();
        NarrativeSections.Clear();
        Findings.Clear();
        ChartCards.Clear();
        Citations.Clear();
    }

    private static void ReplaceItems<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
