using System.Globalization;
using System.IO;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using AciPdfIntelligence.Core.Contracts;

namespace AciPdfIntelligence.App.Services;

public sealed class WordReportExportService
{
    public Task ExportAsync(string outputPath, ProjectManifest? manifest, QueryResponseRecord response, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new InvalidOperationException("An output file path is required for report export.");
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var report = response.Report ?? BuildFallbackReport(response);

        using var document = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());
        var body = mainPart.Document.Body ?? throw new InvalidOperationException("Failed to create Word document body.");

        AppendTitle(body, report.Title);
        AppendMeta(body, "Question", report.Question);
        AppendMeta(body, "Generated (UTC)", report.GeneratedAtUtc);
        AppendMeta(body, "Confidence", $"{report.Confidence:P0}");
        AppendMeta(body, "Project", manifest?.DocumentId ?? "N/A");
        AppendMeta(body, "Project Path", manifest?.ProjectDirectory ?? "N/A");
        AppendDivider(body);

        AppendHeading(body, "Executive Summary", 1);
        AppendParagraph(body, report.ExecutiveSummary);

        if (!string.IsNullOrWhiteSpace(report.CoverageNote))
        {
            AppendHeading(body, "Coverage Note", 1);
            AppendParagraph(body, report.CoverageNote);
        }

        if (report.Sections.Count > 0)
        {
            AppendHeading(body, "Narrative Sections", 1);
            foreach (var section in report.Sections)
            {
                AppendHeading(body, section.Heading, 2);
                AppendParagraph(body, section.Body);
            }
        }

        if (report.Findings.Count > 0)
        {
            AppendHeading(body, "Key Findings", 1);
            foreach (var finding in report.Findings)
            {
                AppendHeading(body, finding.Title, 2);
                AppendParagraph(body, finding.Insight);
                var evidence = finding.ClaimSourceIds.Count == 0
                    ? "No explicit source IDs"
                    : string.Join(", ", finding.ClaimSourceIds);
                AppendMeta(body, "Grounded Sources", evidence);
            }
        }

        if (report.Equations.Count > 0)
        {
            AppendHeading(body, "Equations", 1);
            foreach (var equation in report.Equations)
            {
                AppendHeading(body, equation.EquationId, 2);
                AppendParagraph(body, equation.EquationText, monospace: true);
                AppendMeta(body, "Source Clause", equation.SourceClauseId);
                AppendMeta(body, "Page", equation.Page.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrWhiteSpace(equation.VariablesSummary))
                {
                    AppendMeta(body, "Variables", equation.VariablesSummary);
                }
                if (!string.IsNullOrWhiteSpace(equation.ContextText))
                {
                    AppendParagraph(body, equation.ContextText);
                }
            }
        }

        if (report.Charts.Count > 0)
        {
            AppendHeading(body, "Chart Insights", 1);
            foreach (var chart in report.Charts)
            {
                AppendHeading(body, $"{chart.Title} ({chart.ChartType})", 2);
                AppendParagraph(body, chart.Summary);
                body.Append(BuildChartTable(chart));
                if (chart.ProvenanceSourceIds.Count > 0)
                {
                    AppendMeta(body, "Chart Provenance", string.Join(", ", chart.ProvenanceSourceIds));
                }
            }
        }

        if (report.Citations.Count > 0)
        {
            AppendHeading(body, "Citations", 1);
            body.Append(BuildCitationTable(report.Citations));
        }

        mainPart.Document.Save();
        return Task.CompletedTask;
    }

    private static QueryReportRecord BuildFallbackReport(QueryResponseRecord response)
    {
        return new QueryReportRecord
        {
            Title = string.IsNullOrWhiteSpace(response.Question) ? "Prompt report" : response.Question,
            Question = response.Question,
            GeneratedAtUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Confidence = response.Confidence,
            ExecutiveSummary = string.IsNullOrWhiteSpace(response.Answer) ? "No summary is available." : response.Answer,
            Sections =
            [
                new ReportSectionRecord
                {
                    Heading = "Grounded Answer",
                    Body = string.IsNullOrWhiteSpace(response.Answer) ? "No grounded answer is available." : response.Answer
                }
            ],
            Findings =
            [
                new ReportFindingRecord
                {
                    Title = "Grounded Sources",
                    Insight = $"The response referenced {response.SourceIds.Count} source clause(s).",
                    ClaimSourceIds = response.SourceIds
                }
            ],
            Citations = response.Sources.Select(source => new ReportCitationRecord
            {
                SourceId = source.Id,
                Page = source.Page,
                ArtifactKind = "clause",
                Excerpt = source.Excerpt
            }).ToList(),
            CoverageNote = "Legacy report fallback was used because the structured report payload was unavailable."
        };
    }

    private static void AppendTitle(Body body, string text)
    {
        body.Append(
            new Paragraph(
                new ParagraphProperties(
                    new SpacingBetweenLines { After = "200" }),
                BuildRun(text, bold: true, size: 36)));
    }

    private static void AppendHeading(Body body, string text, int level)
    {
        var size = level == 1 ? "30" : "26";
        body.Append(
            new Paragraph(
                new ParagraphProperties(
                    new SpacingBetweenLines { Before = "220", After = "110" }),
                BuildRun(text, bold: true, size: int.Parse(size, CultureInfo.InvariantCulture))));
    }

    private static void AppendParagraph(Body body, string text, bool monospace = false)
    {
        body.Append(
            new Paragraph(
                new ParagraphProperties(
                    new SpacingBetweenLines { After = "120" }),
                BuildRun(text, size: 24, font: monospace ? "Consolas" : "Calibri")));
    }

    private static void AppendMeta(Body body, string label, string value)
    {
        body.Append(
            new Paragraph(
                new ParagraphProperties(new SpacingBetweenLines { After = "80" }),
                BuildRun($"{label}: ", bold: true, size: 21),
                BuildRun(value, size: 21)));
    }

    private static void AppendDivider(Body body)
    {
        body.Append(
            new Paragraph(
                new ParagraphProperties(new SpacingBetweenLines { After = "120", Before = "120" }),
                BuildRun(" ", size: 6)));
    }

    private static Run BuildRun(string text, bool bold = false, int size = 24, string font = "Calibri")
    {
        return new Run(
            new RunProperties(
                new RunFonts { Ascii = font, HighAnsi = font, EastAsia = font },
                new FontSize { Val = size.ToString(CultureInfo.InvariantCulture) },
                new Bold { Val = bold }),
            new Text(text ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static Table BuildChartTable(ReportChartRecord chart)
    {
        var table = BuildTableSkeleton();
        table.Append(
            BuildRow("Label", "Value", "Visual"));

        var max = Math.Max(chart.Points.Max(point => point.Value), 1.0);
        foreach (var point in chart.Points)
        {
            var barWidth = (int)Math.Round((point.Value / max) * 24.0, MidpointRounding.AwayFromZero);
            var bar = new string('|', Math.Max(1, barWidth));
            table.Append(BuildRow(
                point.Label,
                point.Value.ToString("0.###", CultureInfo.InvariantCulture),
                bar));
        }

        return table;
    }

    private static Table BuildCitationTable(IReadOnlyList<ReportCitationRecord> citations)
    {
        var table = BuildTableSkeleton();
        table.Append(BuildRow("Source", "Page", "Kind", "Excerpt"));
        foreach (var citation in citations)
        {
            table.Append(BuildRow(
                citation.SourceId,
                citation.Page.ToString(CultureInfo.InvariantCulture),
                citation.ArtifactKind,
                citation.Excerpt));
        }
        return table;
    }

    private static Table BuildTableSkeleton()
    {
        return new Table(
            new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4 },
                    new BottomBorder { Val = BorderValues.Single, Size = 4 },
                    new LeftBorder { Val = BorderValues.Single, Size = 4 },
                    new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 3 },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 3 })));
    }

    private static TableRow BuildRow(params string[] values)
    {
        var row = new TableRow();
        foreach (var value in values)
        {
            row.Append(
                new TableCell(
                    new TableCellProperties(new TableCellWidth { Type = TableWidthUnitValues.Auto }),
                    new Paragraph(BuildRun(value, size: 20))));
        }

        return row;
    }
}
