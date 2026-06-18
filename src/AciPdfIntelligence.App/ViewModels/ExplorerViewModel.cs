using System.Collections.ObjectModel;
using AciPdfIntelligence.Core.Contracts;

namespace AciPdfIntelligence.App.ViewModels;

public sealed class ExplorerViewModel : ObservableObject
{
    private string _summary = "Import a document to inspect structured clauses, equations, tables, figures, and relationships.";
    private string? _selectedSourceId;
    private int _selectedTabIndex;
    private PageInsightRecord? _selectedPageInsight;
    private ClauseRecord? _selectedClause;
    private DefinitionRecord? _selectedDefinition;
    private TableRecord? _selectedTable;
    private FigureRecord? _selectedFigure;
    private EquationRecord? _selectedEquation;
    private RelationshipRecord? _selectedRelationship;

    public ExplorerViewModel()
    {
        PageInsights = new ObservableCollection<PageInsightRecord>();
        Clauses = new ObservableCollection<ClauseRecord>();
        Definitions = new ObservableCollection<DefinitionRecord>();
        Tables = new ObservableCollection<TableRecord>();
        Figures = new ObservableCollection<FigureRecord>();
        Equations = new ObservableCollection<EquationRecord>();
        Relationships = new ObservableCollection<RelationshipRecord>();
    }

    public ObservableCollection<PageInsightRecord> PageInsights { get; }

    public ObservableCollection<ClauseRecord> Clauses { get; }

    public ObservableCollection<DefinitionRecord> Definitions { get; }

    public ObservableCollection<TableRecord> Tables { get; }

    public ObservableCollection<FigureRecord> Figures { get; }

    public ObservableCollection<EquationRecord> Equations { get; }

    public ObservableCollection<RelationshipRecord> Relationships { get; }

    public string Summary
    {
        get => _summary;
        set => SetProperty(ref _summary, value);
    }

    public string? SelectedSourceId
    {
        get => _selectedSourceId;
        set => SetProperty(ref _selectedSourceId, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => SetProperty(ref _selectedTabIndex, value);
    }

    public PageInsightRecord? SelectedPageInsight
    {
        get => _selectedPageInsight;
        set => SetProperty(ref _selectedPageInsight, value);
    }

    public ClauseRecord? SelectedClause
    {
        get => _selectedClause;
        set => SetProperty(ref _selectedClause, value);
    }

    public DefinitionRecord? SelectedDefinition
    {
        get => _selectedDefinition;
        set => SetProperty(ref _selectedDefinition, value);
    }

    public TableRecord? SelectedTable
    {
        get => _selectedTable;
        set => SetProperty(ref _selectedTable, value);
    }

    public FigureRecord? SelectedFigure
    {
        get => _selectedFigure;
        set => SetProperty(ref _selectedFigure, value);
    }

    public EquationRecord? SelectedEquation
    {
        get => _selectedEquation;
        set => SetProperty(ref _selectedEquation, value);
    }

    public RelationshipRecord? SelectedRelationship
    {
        get => _selectedRelationship;
        set => SetProperty(ref _selectedRelationship, value);
    }

    public void Load(ProjectSnapshot snapshot)
    {
        ReplaceItems(PageInsights, snapshot.PageInsights.OrderBy(item => item.PageNumber).ToList());
        ReplaceItems(Clauses, snapshot.Clauses);
        ReplaceItems(Definitions, snapshot.Definitions);
        ReplaceItems(Tables, snapshot.Tables);
        ReplaceItems(Figures, snapshot.Figures);
        ReplaceItems(Equations, snapshot.Equations);
        ReplaceItems(Relationships, snapshot.Relationships);

        SelectedPageInsight = PageInsights.FirstOrDefault();
        SelectedClause = Clauses.FirstOrDefault();
        SelectedDefinition = Definitions.FirstOrDefault();
        SelectedTable = Tables.FirstOrDefault();
        SelectedFigure = Figures.FirstOrDefault();
        SelectedEquation = Equations.FirstOrDefault();
        SelectedRelationship = Relationships.FirstOrDefault();
        SelectedTabIndex = 0;

        if (snapshot.Manifest is null)
        {
            Summary = "Project manifest is missing.";
            return;
        }

        var averageCoverage = snapshot.PageInsights.Count == 0
            ? 0
            : snapshot.PageInsights.Average(item => item.CoveragePercent);
        var weakPages = snapshot.PageInsights.Count(item => item.CoveragePercent < 45);

        Summary = $"Document {snapshot.Manifest.DocumentId} loaded. Pages: {snapshot.Manifest.PdfPageCount}, average page coverage: {averageCoverage:F0}%, low-coverage pages: {weakPages}, clauses: {snapshot.Clauses.Count}, equations: {snapshot.Equations.Count}, tables: {snapshot.Tables.Count}, figures: {snapshot.Figures.Count}, relationships: {snapshot.Relationships.Count}.";

        if (!string.IsNullOrWhiteSpace(SelectedSourceId))
        {
            FocusSource(SelectedSourceId);
        }
    }

    public void FocusSource(string sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            return;
        }

        SelectedSourceId = sourceId;

        var clause = Clauses.FirstOrDefault(item => string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (clause is not null)
        {
            SelectedTabIndex = 1;
            SelectedClause = clause;
            return;
        }

        var equation = Equations.FirstOrDefault(item => string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (equation is not null)
        {
            SelectedTabIndex = 2;
            SelectedEquation = equation;
            return;
        }

        var table = Tables.FirstOrDefault(item => string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (table is not null)
        {
            SelectedTabIndex = 3;
            SelectedTable = table;
            return;
        }

        var definition = Definitions.FirstOrDefault(item => string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (definition is not null)
        {
            SelectedTabIndex = 4;
            SelectedDefinition = definition;
            return;
        }

        var figure = Figures.FirstOrDefault(item => string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (figure is not null)
        {
            SelectedTabIndex = 5;
            SelectedFigure = figure;
            return;
        }

        var relationship = Relationships.FirstOrDefault(item =>
            string.Equals(item.SourceId, sourceId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.TargetId, sourceId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase));
        if (relationship is not null)
        {
            SelectedTabIndex = 6;
            SelectedRelationship = relationship;
            return;
        }

        var linkedEquation = Equations.FirstOrDefault(item => string.Equals(item.SourceClauseId, sourceId, StringComparison.OrdinalIgnoreCase));
        if (linkedEquation is not null)
        {
            SelectedTabIndex = 2;
            SelectedEquation = linkedEquation;
            return;
        }

        var linkedDefinition = Definitions.FirstOrDefault(item => string.Equals(item.SourceClauseId, sourceId, StringComparison.OrdinalIgnoreCase));
        if (linkedDefinition is not null)
        {
            SelectedTabIndex = 4;
            SelectedDefinition = linkedDefinition;
            return;
        }

        var linkedTable = Tables.FirstOrDefault(item => string.Equals(item.SourceClauseId, sourceId, StringComparison.OrdinalIgnoreCase));
        if (linkedTable is not null)
        {
            SelectedTabIndex = 3;
            SelectedTable = linkedTable;
            return;
        }

        var linkedFigure = Figures.FirstOrDefault(item => string.Equals(item.SourceClauseId, sourceId, StringComparison.OrdinalIgnoreCase));
        if (linkedFigure is not null)
        {
            SelectedTabIndex = 5;
            SelectedFigure = linkedFigure;
        }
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