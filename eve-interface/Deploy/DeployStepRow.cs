using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using maas.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;


namespace maas.Deploy;

// What a row knows about its resource without asking Azure: it holds a value, knows there is none, or has no record because the step is an action.
// Held and known-absent are different facts, and a value we hold is never reported as unknown.
public enum DeployStepKnowledgeKind
{
    Held,
    KnownAbsent,
    NoRecord
}

// Value, where it came from, and which deployment produced it, because the deployment state file can name a resource from an earlier stack that the app still uses.
public sealed record DeployStepKnowledge(
    DeployStepKnowledgeKind Kind,
    string? Value,
    string Source,
    string? Timestamp,
    string? Note = null)
{
    public string? ResourceName { get; init; }
}

// One labelled fact behind a row's chevron; a row expands only when it holds something the collapsed line cannot show.
public sealed record DeployStepDetail(string Label, string Value);

// One row in the Deploy step list; steps that depend on another resource are nested as children, and Deploy All starts a child once its parent has finished.
public sealed class DeployStepRow : INotifyPropertyChanged, IFilterableRow<DeployStepRow>
{
    private string _status = "Not checked";
    private string _name = string.Empty;
    private DeployStepState _state = DeployStepState.Unconfirmed;
    private bool _isEnabled = true;
    private bool _isChecking;
    private bool _isExpanded;

    // True while what the row shows was read from configuration rather than observed. A probe may replace a seeded value but never what a run reported: eve-documentation/DECISIONS.md#decision-a-probe-never-overwrites-what-a-step-reported.
    private bool _isSeeded;

    // The bare value the row was seeded with, kept apart from Status because Status has a reason appended when a check fails.
    private string _heldValue = string.Empty;

    // What the last deploy step said, kept so the confirmation that follows can carry why a resource is not deployed.
    private string? _lastDeployNote;

    // Set at seed time when the value we hold plainly belongs to another deployment, and carried into the probe's verdict.
    private string? _wrongDeployment;

    // True once a step has run here and reported values. See WasProducedByThisRun.
    private bool _producedByThisRun;

    public DeployStepRow(IDeployStep step)
    {
        Step = step;
        Selection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeploySelection.Selected))
                OnPropertyChanged(nameof(RowBackground));
        };
    }

    public IDeployStep Step { get; }

    public DeploySelection Selection { get; } = new();

    public DeployRowResult? LastResult { get; private set; }

    public string ResultMessage => LastResult?.Status ?? string.Empty;

    public Visibility ResultVisibility => LastResult is null ? Visibility.Collapsed : Visibility.Visible;

    public string DetailHeadline => DeployRowDisplay.Headline(ResultMessage, Details.Select(detail => (detail.Label, detail.Value)));

    public Visibility DetailHeadlineVisibility => string.IsNullOrEmpty(DetailHeadline) ? Visibility.Collapsed : Visibility.Visible;

    public DeployRowResult RecordResult(string operation, bool dependencySucceeded, string targetIdentity)
    {
        var completedAt = DateTimeOffset.Now;
        Provenance = DeployProvenance.OperationResult(operation, completedAt, _state, dependencySucceeded);
        LastResult = new DeployRowResult(operation, completedAt, _state, Status, Provenance,
            Details.Select(detail => new DeployRowResultDetail(detail.Label, detail.Value)).ToArray(),
            ProbeEvidence.ToArray(), dependencySucceeded) { TargetIdentity = targetIdentity };
        RaiseResultDependents();
        return LastResult;
    }

    public void RestoreResult(DeployRowResult result)
    {
        LastResult = result;
        _isSeeded = false;
        _producedByThisRun = result.DependencySucceeded;
        _lastDeployNote = null;
        _wrongDeployment = null;
        Provenance = result.Provenance;
        SetDetails(result.Details.Select(detail => new DeployStepDetail(detail.Label, detail.Value)));
        SetProbeEvidence(result.Evidence);
        _pending = Step.PendingByDefault;
        SetState(result.State, result.Status);
        RaiseResultDependents();
    }

    private void RaiseResultDependents()
    {
        OnPropertyChanged(nameof(LastResult));
        OnPropertyChanged(nameof(ResultMessage));
        OnPropertyChanged(nameof(ResultVisibility));
        OnPropertyChanged(nameof(DetailHeadline));
        OnPropertyChanged(nameof(DetailHeadlineVisibility));
        OnDetailChanged();
    }

    // The resting state, for callers that ask a question about the deployment as a whole rather than
    // about this row.
    public DeployStepState State => _state;

    // True when the whole step deploys into the permanent group. Not badged, because permanence is a property of the resource rather than a state of this run.
    public bool IsPermanent => Step.Target == DeployTarget.Permanent;

    // The row this one is nested under, or null at the top, because the parent is a dependency the tree draws rather than one a step declares.
    public DeployStepRow? Parent { get; private set; }

    public string Name
    {
        get => _name;
        private set
        {
            if (_name == value)
                return;

            _name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResourceTypeLabel));
            OnPropertyChanged(nameof(DependentDisplayName));
            OnPropertyChanged(nameof(DependsOnMe));
            OnPropertyChanged(nameof(Comments));
            OnPropertyChanged(nameof(NameTooltip));
            OnPropertyChanged(nameof(CommentsTooltip));
        }
    }

    public string? NameTooltip => DeployRowDisplay.Tooltip(Name);

    public string DependentDisplayName => DeployDependencyNames.DisplayName(Name, ResourceType);

    // The rows this one needs: its tree parent, what it declares in AlsoRequires, and any row naming it in RequiredBy.
    // Read from the same directory as Dependents, so the two directions can never disagree.
    private IReadOnlyList<DeployStepRow> _dependencies = Array.Empty<DeployStepRow>();

    public IReadOnlyList<DeployStepRow> Dependencies => _dependencies;

    public Visibility DependsOnVisibility =>
        Dependencies.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // The reverse direction, which also carries the edges nesting cannot draw where a dependent lives in another branch.
    public string DependsOnMe
    {
        get => string.Join(", ", Dependents.Select(dependent => dependent.DependentDisplayName));
    }

    private IReadOnlyList<DeployStepRow> _dependents = Array.Empty<DeployStepRow>();

    public IReadOnlyList<DeployStepRow> Dependents => _dependents;

    // Called once, after the forest is assembled, with every root in it.
    public static void LinkResourceTypes(IEnumerable<DeployStepRow> roots)
    {
        var all = roots.SelectMany(root => root.SelfAndDescendants()).ToArray();

        var dependencyDirectory = DeploySelection.Dependencies(all.Select(row => new DeployDependencyRow(
            row.Step.Id, row.Step.Title, row.Parent?.Step.Id, row.Step.AlsoRequires, row.Step.RequiredBy)));
        var byId = all.ToDictionary(row => row.Step.Id, StringComparer.Ordinal);

        foreach (var row in all)
        {
            row.SetDependents(dependencyDirectory
                .Where(pair => pair.Value.Contains(row.Step.Id, StringComparer.Ordinal))
                .Select(pair => byId[pair.Key])
                .ToArray());
            row._dependencies = dependencyDirectory.TryGetValue(row.Step.Id, out var prerequisites)
                ? prerequisites.Select(id => byId[id]).ToArray()
                : Array.Empty<DeployStepRow>();
            row.OnPropertyChanged(nameof(Dependencies));
            row.OnPropertyChanged(nameof(DependsOnVisibility));
            row.OnPropertyChanged(nameof(DependencyCounts));
            row.OnDetailChanged();
            row.OnPropertyChanged(nameof(DependsOnMe));
            row.OnPropertyChanged(nameof(DependsOnMeVisibility));
            row.OnPropertyChanged(nameof(ParentsChildrenPipeVisibility));
        }
    }

    private void SetDependents(IReadOnlyList<DeployStepRow> dependents)
    {
        _dependents = dependents;
        OnPropertyChanged(nameof(Dependents));
        OnPropertyChanged(nameof(DependsOnMeVisibility));
        OnPropertyChanged(nameof(DependencyCounts));
        OnDetailChanged();
    }

    public Visibility DependsOnMeVisibility =>
        Dependents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // The pipe between Parents and Children, drawn only when the row has both.
    public Visibility ParentsChildrenPipeVisibility =>
        Dependencies.Count > 0 && Dependents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // The cell shows parents then children, as counts; the pills for both directions are in the row's own expanded detail.
    public string DependencyCounts => DeployDependencyNames.CountPairText(Dependencies.Count, Dependents.Count);

    // True when this row's content came from a step that ran here. A run knows values nothing else can compute, so re-seeding leaves them alone.
    // A flag rather than a state, because who produced the values is separate from whether Azure agrees they are right.
    public bool WasProducedByThisRun => _producedByThisRun;

    // The checked settings, one per line, behind their own chevron inside the row's detail, closed by default so opening a row to read a resource id does not dump every declaration.
    public ObservableCollection<string> CheckedSettings { get; } = new();

    public void SetCheckedSettings(IEnumerable<string> settings)
    {
        CheckedSettings.Clear();

        foreach (string setting in settings)
            CheckedSettings.Add(setting);

        OnPropertyChanged(nameof(HasCheckedSettings));
        OnPropertyChanged(nameof(CheckedSettingsSectionVisibility));
        OnDetailChanged();
    }

    public bool HasCheckedSettings => CheckedSettings.Count > 0;

    public Visibility CheckedSettingsSectionVisibility =>
        HasCheckedSettings ? Visibility.Visible : Visibility.Collapsed;

    private bool _isSettingsExpanded;

    public bool IsSettingsExpanded
    {
        get => _isSettingsExpanded;
        set
        {
            if (_isSettingsExpanded == value)
                return;

            _isSettingsExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CheckedSettingsDetailVisibility));
            OnPropertyChanged(nameof(CheckedSettingsGlyph));
        }
    }

    public Visibility CheckedSettingsDetailVisibility =>
        _isSettingsExpanded && HasCheckedSettings ? Visibility.Visible : Visibility.Collapsed;

    public string CheckedSettingsGlyph => _isSettingsExpanded ? "\uE70D" : "\uE70E";

    // What the last check actually found: the call made, the status returned and one line per comparison, as opposed to the declared set in CheckedSettings.
    // It is shown on the row because a badge that cannot show its working is asking to be trusted.
    public ObservableCollection<string> ProbeEvidence { get; } = new();

    public void SetProbeEvidence(IEnumerable<string> evidence)
    {
        ProbeEvidence.Clear();

        foreach (string line in evidence)
            ProbeEvidence.Add(line);

        OnPropertyChanged(nameof(HasProbeEvidence));
        OnPropertyChanged(nameof(ProbeEvidenceText));
        OnPropertyChanged(nameof(ProbeEvidenceSectionVisibility));
        OnPropertyChanged(nameof(ProbeEvidenceInlineVisibility));
        OnPropertyChanged(nameof(ProbeEvidenceDetailVisibility));
        OnDetailChanged();
    }

    public bool HasProbeEvidence => ProbeEvidence.Count > 0;

    public string ProbeEvidenceText => DeployRowDisplay.JoinEvidence(ProbeEvidence);

    private bool ProbeEvidenceIsShort => DeployRowDisplay.EvidenceFitsOnOneLine(ProbeEvidenceText);

    // Short evidence sits on the label's own line; only longer evidence gets a chevron.
    public Visibility ProbeEvidenceInlineVisibility =>
        HasProbeEvidence && ProbeEvidenceIsShort ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ProbeEvidenceSectionVisibility =>
        HasProbeEvidence && !ProbeEvidenceIsShort ? Visibility.Visible : Visibility.Collapsed;

    // Open by default, unlike the checked settings, because a reader who opens a row badged ERROR is opening it for exactly this evidence.
    private bool _isEvidenceExpanded = true;

    public bool IsEvidenceExpanded
    {
        get => _isEvidenceExpanded;
        set
        {
            if (_isEvidenceExpanded == value)
                return;

            _isEvidenceExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProbeEvidenceDetailVisibility));
            OnPropertyChanged(nameof(ProbeEvidenceGlyph));
        }
    }

    public Visibility ProbeEvidenceDetailVisibility =>
        _isEvidenceExpanded && HasProbeEvidence ? Visibility.Visible : Visibility.Collapsed;

    public string ProbeEvidenceGlyph => _isEvidenceExpanded ? "\uE70D" : "\uE70E";

    // The security grants this step makes, one per line, behind their own chevron, so who holds what is visible without reading the source.
    public ObservableCollection<string> SecurityGrants { get; } = new();

    public void SetSecurityGrants(IEnumerable<string> grants)
    {
        SecurityGrants.Clear();

        foreach (string grant in grants)
            SecurityGrants.Add(grant);

        OnPropertyChanged(nameof(HasSecurityGrants));
        OnPropertyChanged(nameof(SecurityGrantsSectionVisibility));
        OnDetailChanged();
    }

    public bool HasSecurityGrants => SecurityGrants.Count > 0;

    public Visibility SecurityGrantsSectionVisibility =>
        HasSecurityGrants ? Visibility.Visible : Visibility.Collapsed;

    private bool _isGrantsExpanded;

    public bool IsGrantsExpanded
    {
        get => _isGrantsExpanded;
        set
        {
            if (_isGrantsExpanded == value)
                return;

            _isGrantsExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SecurityGrantsDetailVisibility));
            OnPropertyChanged(nameof(SecurityGrantsGlyph));
        }
    }

    public Visibility SecurityGrantsDetailVisibility =>
        _isGrantsExpanded && HasSecurityGrants ? Visibility.Visible : Visibility.Collapsed;

    public string SecurityGrantsGlyph => _isGrantsExpanded ? "\uE70D" : "\uE70E";

    // The values eve needs from this resource, shown as editable fields in the box itself because they are what the app runs on, two per line.
    public ObservableCollection<DeploySettingPair> SettingPairs { get; } = new();

    private bool _hasSettings;

    public Visibility SettingsVisibility => _hasSettings ? Visibility.Visible : Visibility.Collapsed;

    public void SetSettings(IEnumerable<DeploySetting> settings)
    {
        var list = settings.ToList();
        _hasSettings = list.Count > 0;

        SettingPairs.Clear();
        foreach (DeploySettingPair pair in DeploySettingPair.Pair(list))
            SettingPairs.Add(pair);

        OnPropertyChanged(nameof(SettingsVisibility));
        OnDetailChanged();
    }

    // The System detail rows that describe this resource. They are diagnostics rather than settings,
    // so they render as one concatenated line rather than a row each.
    public ObservableCollection<DeployRow> InfoRows { get; } = new();

    private string _infoSummary = string.Empty;

    public string InfoSummary
    {
        get => _infoSummary;
        private set
        {
            if (_infoSummary == value)
                return;

            _infoSummary = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InfoVisibility));
        }
    }

    public Visibility InfoVisibility => string.IsNullOrWhiteSpace(_infoSummary) ? Visibility.Collapsed : Visibility.Visible;

    public void SetInfoRows(IEnumerable<DeployRow> rows)
    {
        InfoRows.Clear();
        foreach (DeployRow row in rows)
            InfoRows.Add(row);

        InfoSummary = DeployRow.Summarize(InfoRows);
        OnDetailChanged();
    }

    // Steps that depend on this one, rendered indented beneath it.
    public ObservableCollection<DeployStepRow> Children { get; } = new();

    public Visibility ChildrenVisibility => Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // The window's choices replace this one, so an expanded or collapsed row survives the reseed that rebuilds every row.
    private DeployTreeCollapseChoices _collapseChoices = new();

    public void UseCollapseChoices(DeployTreeCollapseChoices choices)
    {
        _collapseChoices = choices;
        RaiseExpandChanged();
    }

    public bool AreChildrenShown
    {
        get => _collapseChoices.AreChildrenShown(Step.Id, Depth);
        set
        {
            _collapseChoices.Choose(Step.Id, value);
            RaiseExpandChanged();
        }
    }

    public void RaiseExpandChanged() => OnPropertyChanged(nameof(AreChildrenShown));

    // The rows that need this one but live elsewhere, drawn here as mirrors; set once the whole tree exists.
    public IReadOnlyList<DeployStepRow> Mirrors { get; private set; } = [];

    public bool HasRowsBeneath => Children.Count > 0 || Mirrors.Count > 0;

    public void UseMirrors(IReadOnlyList<DeployStepRow> mirrors) => Mirrors = mirrors;

    // How deep this row sits in the dependency tree; DeployTreeEntry turns it into the box's indent.
    public int Depth { get; private set; }

    public double DetailWidth => DeployColumnLayout.IndentedDetailWidth(Columns.DetailWidth, Depth);

    private void SetDepth(int depth)
    {
        Depth = depth;
        OnPropertyChanged(nameof(Depth));
        OnPropertyChanged(nameof(DetailWidth));

        foreach (DeployStepRow child in Children)
            child.SetDepth(depth + 1);
    }

    public DeployStepRow WithChildren(params DeployStepRow[] children)
    {
        foreach (DeployStepRow child in children)
        {
            Children.Add(child);
            child.Parent = this;
            child.SetDepth(Depth + 1);

            child.OnPropertyChanged(nameof(Parent));
        }

        OnPropertyChanged(nameof(ChildrenVisibility));
        OnPropertyChanged(nameof(DependsOnMe));
        OnPropertyChanged(nameof(DependsOnMeVisibility));
        return this;
    }

    // This step followed by every descendant, in the order Deploy All should run them.
    public IEnumerable<DeployStepRow> SelfAndDescendants()
        => new[] { this }.Concat(Children.SelectMany(child => child.SelfAndDescendants()));

    // What the filter box searches: the four visible text columns and nothing else, so a match always has a visible reason.
    public IEnumerable<string> SearchableFields
    {
        get
        {
            yield return ResourceType;
            yield return Name;
            yield return DependsOnMe;
            yield return Comments;
        }
    }

    public IEnumerable<DeployStepRow> FilterChildren => Children;

    // The column widths belong to the list and not to this row, because each row is its own Grid and an Auto column would stop the rows lining up.
    // It is never null, so a row built before the list exists still renders at the floors.
    public DeployColumnLayout Columns { get; private set; } = new();

    public void UseColumns(DeployColumnLayout columns)
    {
        Columns.PropertyChanged -= ColumnsChanged;
        Columns = columns ?? throw new ArgumentNullException(nameof(columns));
        Columns.PropertyChanged += ColumnsChanged;
        OnPropertyChanged(nameof(Columns));
        OnPropertyChanged(nameof(DetailWidth));
    }

    private void ColumnsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeployColumnLayout.DetailWidth))
            OnPropertyChanged(nameof(DetailWidth));
    }

    // The row contributes its actual name, verdict text and badge words; Comments takes the remaining width.
    public DeployColumnCell ColumnCell() => ColumnCell(Depth);

    // A mirror is drawn deeper than the row's own place, so the cell is measured at the depth it is drawn at.
    public DeployColumnCell ColumnCell(int depth)
        => new(depth, ResourceTypeLabel, IsManual, Name, DependsOnMe, Comments,
            string.IsNullOrWhiteSpace(BadgeText) ? Controls.StatusBadge.LabelFor(BadgeState) : BadgeText,
            IsBusy);

    // A ticked row is light blue so what Deploy will run stands out; every other row is plain white.
    public Brush RowBackground
        => Selection.Selected
            ? new SolidColorBrush(Color.FromArgb(0xFF, 0x2E, 0x5F, 0x8C))
            : StyleBrushes.Named("BoxBrush");

    public string Title => Step.Title;

    // What the Resource Type column shows: the platform's type and the role it plays here, rather than this repository's name for the step.
    // The title stays the identity AlsoRequires and RequiredBy are written against, and moves to the tooltip.
    public string ResourceType => Step.ResourceType;

    public string ResourceTypeLabel => DeployRowDisplay.ResourceTypeLabel(Step.ResourceType, Name);

    // Title first, because the tooltip is where the reader goes when the cell did not say which row this is.
    // The cell's own text leads it, so a tooltip on a trimmed cell does not read as a tooltip for something else.
    public string ResourceTypeTooltip => $"{Step.ResourceType} · {Step.Title} — {Step.Description}";

    // Who performs this step's work, read straight off the step because it cannot change while the app runs, so nothing raises PropertyChanged for it.
    public bool IsManual => Step.Kind == DeployStepKind.Manual;

    public Visibility ManualVisibility => IsManual ? Visibility.Visible : Visibility.Collapsed;

    // Every Data Explorer table and function row shares the client's few command slots, so it runs fewer at once than the slider allows.
    public static bool RunsFewerAtOnce(IDeployStep step) => step is DeployDataExplorerTable or DeployDataExplorerFunction;

    public Visibility FewerAtOnceVisibility => RunsFewerAtOnce(Step) ? Visibility.Visible : Visibility.Collapsed;

    // What the badge says on hover: the step's own instruction where it has one, otherwise the badge's generic definition.
    public string ManualInstruction
        => string.IsNullOrWhiteSpace(Step.ManualInstruction)
            ? "A person performs this step's work, because Azure exposes no way to automate it."
            : Step.ManualInstruction!;

    public string Description => Step.Description;

    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value)
                return;

            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Comments));
            OnPropertyChanged(nameof(CommentsTooltip));
        }
    }

    public string Comments => DeployRowDisplay.Comments(_state, Status, Name);

    public string? CommentsTooltip => DeployRowDisplay.Tooltip(Comments);

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
                return;

            _isEnabled = value;
            OnPropertyChanged();
        }
    }

    // Deploying, as opposed to merely busy. The Deploy button guard uses this, so a probe running on
    // tab load does not silently swallow a click.
    public bool IsRunning => _state == DeployStepState.Running;

    // Anything worth showing a spinner for, which includes a probe. The badge owns the ring, so the row publishes no separate visibility.
    public bool IsBusy => IsRunning || _isChecking;

    // The row is one line until asked otherwise, which is what lets a whole deployment fit on screen.
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;

            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DetailVisibility));
            OnPropertyChanged(nameof(ExpandGlyph));
        }
    }

    public Visibility DetailVisibility => _isExpanded && HasDetail ? Visibility.Visible : Visibility.Collapsed;

    public string ExpandGlyph => _isExpanded ? "\uE70D" : "\uE70E";

    // What this row can say that its one line cannot. Filled from the deploy result, from what a
    // run reported, or from the settings and properties attached to the box.
    public ObservableCollection<DeployStepDetail> Details { get; } = new();

    public bool HasDetail => LastResult is not null || Dependents.Count > 0 || Dependencies.Count > 0 || Details.Count > 0 || SettingPairs.Count > 0 || InfoRows.Count > 0 || CheckedSettings.Count > 0 || SecurityGrants.Count > 0 || ProbeEvidence.Count > 0;

    // No chevron without detail: an expander that opens on nothing beyond the line above it is worse than none,
    // because it has to be tried before that is known.
    public Visibility ExpanderVisibility => HasDetail ? Visibility.Visible : Visibility.Collapsed;

    // The type name is a link when there is detail to open and plain text when there is not.
    public Visibility NoDetailVisibility => HasDetail ? Visibility.Collapsed : Visibility.Visible;

    public void SetDetails(IEnumerable<DeployStepDetail> details)
    {
        Details.Clear();

        foreach (DeployStepDetail detail in details)
        {
            if (!string.IsNullOrWhiteSpace(detail.Value))
                Details.Add(detail);
        }

        OnPropertyChanged(nameof(DetailHeadline));
        OnPropertyChanged(nameof(DetailHeadlineVisibility));
        OnDetailChanged();
    }

    // What the shared badge renders; the row says which state it is in and the control owns how that looks.
    public BadgeState BadgeState => DeployRowDisplay.Badge(_state, _isChecking);

    // Where this row's value came from, shown beside the value rather than left for the reader to
    // work out. Empty when the row has no value to attribute.
    private string _provenance = string.Empty;

    public string Provenance
    {
        get => _provenance;
        private set
        {
            if (_provenance == value)
                return;

            _provenance = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProvenanceVisibility));
        }
    }

    // Every row states its own source, so a row with no source is simply the case where there is nothing to show.
    public Visibility ProvenanceVisibility =>
        !string.IsNullOrWhiteSpace(_provenance)
            ? Visibility.Visible
            : Visibility.Collapsed;

    // Seeds the row from what the app already holds, before anything asks Azure.
    // Everything lands on UNCONFIRMED, because seeding reads a file and establishes nothing; the probe that follows decides.
    public void MarkKnown(DeployStepKnowledge knowledge, string? headerTimestamp)
    {
        // What a run reported outranks anything read from a file, so seeding never disturbs it.
        // WasProducedByThisRun is in the guard as well as the state, because a just-succeeded step rests at Unconfirmed and would otherwise look untouched.
        if (LastResult is not null || DeployStepStatePolicy.IsHeldByRun(_state)
            || (!_isSeeded && (_producedByThisRun || _state is not DeployStepState.Unconfirmed)))
            return;

        Name = DeployRowDisplay.Name(
            Step.Id,
            knowledge.Kind == DeployStepKnowledgeKind.Held,
            knowledge.Value,
            knowledge.ResourceName);

        switch (knowledge.Kind)
        {
            case DeployStepKnowledgeKind.KnownAbsent:
                Provenance = knowledge.Source;
                SetState(DeployStepState.Unconfirmed, knowledge.Note ?? "None recorded");
                _heldValue = string.Empty;
                _isSeeded = true;
                return;

            case DeployStepKnowledgeKind.NoRecord:
                Provenance = string.Empty;
                SetState(DeployStepState.Unconfirmed, knowledge.Note ?? "Nothing is recorded for this step");
                _heldValue = string.Empty;
                _isSeeded = true;
                return;
        }

        bool fromAnotherDeployment =
            !string.IsNullOrWhiteSpace(knowledge.Timestamp) &&
            !string.IsNullOrWhiteSpace(headerTimestamp) &&
            !string.Equals(knowledge.Timestamp, headerTimestamp, StringComparison.OrdinalIgnoreCase);

        // Stated on the row rather than left to a source label, because a resource can come from an earlier stack while every other row names the current one.
        Provenance = fromAnotherDeployment
            ? DeployProvenance.FromAnotherDeployment(knowledge.Timestamp!, headerTimestamp, knowledge.Source)
            : knowledge.Source;

        // Carried into the probe's verdict rather than badged here, because the probe confirms or overturns it by looking for the deployment the header names.
        _wrongDeployment = fromAnotherDeployment
            ? $"what we hold is from deployment {knowledge.Timestamp}, not the {headerTimestamp} this header names"
            : null;

        SetState(DeployStepState.Unconfirmed, knowledge.Value ?? string.Empty);

        _heldValue = knowledge.Value ?? string.Empty;
        _isSeeded = true;
    }

    // Only an explicit operation checks a row; a running deployment still owns its in-flight state.
    private bool ProbeMayNotOverwrite => _state == DeployStepState.Running;

    public void BeginConfirmation()
    {
        _lastDeployNote = null;
        _wrongDeployment = null;
        MarkChecking();
    }

    public void MarkChecking()
    {
        if (ProbeMayNotOverwrite)
            return;

        _isChecking = true;
        RaiseStateDependents();
    }

    public void EndChecking()
    {
        _isChecking = false;
        RaiseStateDependents();
    }

    // Asked, and refused: ERROR rather than a failure to confirm, because a refusal is an access problem the reader has to grant rather than decide.
    // The value we hold is still shown, because being unable to check a value does not stop us running on it.
    public void MarkDenied(string reason, DateTimeOffset checkedAt)
    {
        EndChecking();

        if (ProbeMayNotOverwrite)
            return;

        Provenance = DeployProvenance.Refused(checkedAt);
        _isSeeded = false;

        string held = _heldValue;

        SetState(
            DeployStepState.Error,
            Compose(
                string.IsNullOrWhiteSpace(held)
                    ? $"Refused: {reason}"
                    : $"{held} - REFUSED: {reason}",
                _lastDeployNote,
                _wrongDeployment));
    }

    // Existence is sufficient when no settings are declared; otherwise every declared setting matched.
    public void MarkExists(string detail, DateTimeOffset checkedAt)
    {
        EndChecking();

        if (ProbeMayNotOverwrite)
            return;

        Provenance = DeployProvenance.ConfirmedInAzure(checkedAt);
        _isSeeded = false;
        _lastDeployNote = null;
        _wrongDeployment = null;
        SetState(DeployStepState.Confirmed, DeployRowDisplay.ConfirmedComment(detail));
    }

    public void MarkNotProven(string detail, DateTimeOffset checkedAt, string? pending = null)
    {
        EndChecking();
        if (ProbeMayNotOverwrite)
            return;
        Provenance = DeployProvenance.CheckedAzure(checkedAt);
        _isSeeded = false;
        _lastDeployNote = null;
        _pending = pending ?? Step.PendingByDefault;
        SetState(DeployStepState.NotProven, detail);
    }

    private string? _pending;

    // The badge's own words while the row waits on something it can name; any other state uses the state's word.
    public string? BadgeText => !_isChecking && _state == DeployStepState.NotProven ? _pending : null;

    // Waits on a Configure value. The badge says CONFIGURATION PENDING for every such row, and the comment keeps the setting it needs.
    public void MarkConfigurationPending(string detail, DateTimeOffset checkedAt)
    {
        EndChecking();
        if (ProbeMayNotOverwrite)
            return;
        Provenance = DeployProvenance.CheckedAzure(checkedAt);
        _isSeeded = false;
        _lastDeployNote = null;
        SetState(DeployStepState.ConfigurationPending, detail);
    }

    // Found live, and not as this deployment declares it. A verdict but not a bad one, because the Deploy button on this row closes the difference; see DeployStepState.Divergent.
    public void MarkDiffers(string detail, DateTimeOffset checkedAt)
    {
        EndChecking();

        if (ProbeMayNotOverwrite)
            return;

        Provenance = DeployProvenance.CheckedAzure(checkedAt);
        _isSeeded = false;
        SetState(DeployStepState.Divergent, Compose(detail, _lastDeployNote, _wrongDeployment));
    }

    // Asked, and Azure says it is not there: a verdict, and a bad one, remedied by the Deploy button on the same row.
    public void MarkMissing(string detail, DateTimeOffset checkedAt)
    {
        EndChecking();

        if (ProbeMayNotOverwrite)
            return;

        Provenance = DeployProvenance.CheckedAzure(checkedAt);
        _isSeeded = false;
        SetState(
            DeployStepState.Error,
            Compose($"Not deployed ({detail})", _lastDeployNote, _wrongDeployment));
    }

    // Asked, and no answer that establishes anything. A row that holds a value keeps showing it, and a row that was asked and refused must not look like one nobody asked about.
    // No early return for a seeded row, because that would swallow the reason; the value survives by being kept, not by declining to write.
    public void MarkUnconfirmed(string reason, string? remembered, DateTimeOffset checkedAt)
    {
        EndChecking();

        if (ProbeMayNotOverwrite)
            return;

        // Every Mark stamps the row with when Azure was asked, so a row that was asked and refused does not keep its seeded provenance and look as though the confirm step never started.
        Provenance = DeployProvenance.NoAnswer(checkedAt);

        // What the caller recovered outranks what we seeded, because it came from the deploy result
        // for this timestamp. Either way the row goes on naming the resource.
        string held = string.IsNullOrWhiteSpace(remembered) ? _heldValue : remembered!;
        if (string.IsNullOrWhiteSpace(Name) && Step.Id is not "azure-application-registration")
            Name = DeployRowDisplay.Name(Step.Id, !string.IsNullOrWhiteSpace(held), held, null);

        // An empty reason means the reason is in the banner above the list because it was the same for every row.
        // With nothing held either, the row names the absence of a value rather than pointing at the banner.
        string status = string.IsNullOrWhiteSpace(held)
            ? (string.IsNullOrWhiteSpace(reason)
                ? "No value recorded by any deployment"
                : $"Not confirmed: {reason}")
            : (string.IsNullOrWhiteSpace(reason)
                ? held
                : $"{held} - NOT confirmed: {reason}");

        SetState(
            DeployStepState.FailedToConfirm,
            Compose(status, _lastDeployNote, _wrongDeployment));
    }

    // Queued for this run; it moves to Running when it starts, or to not attempted if the run never reaches it.
    public void MarkPending(string status)
    {
        ClearPreviousResult();
        SetState(DeployStepState.Pending, status);
        IsEnabled = false;
    }

    public void MarkRunning(string status)
    {
        ClearPreviousResult();
        _isSeeded = false;
        Provenance = DeployProvenance.RunningNow;
        SetState(DeployStepState.Running, status);
        IsEnabled = false;
    }

    // A running step narrates itself through the deploy log and the row shows the latest headline. Guarded on Running so a late log line cannot overwrite the outputs or the failure reason.
    public void MarkProgress(string status)
    {
        if (_state != DeployStepState.Running)
            return;

        Status = status;
    }

    // A finished step records what happened and drops back to UNCONFIRMED so the confirmation that follows decides, because we just made it is not evidence the resource exists.
    // The step's account is held in _lastDeployNote and added to whatever verdict comes back.
    public void MarkSucceeded(string status)
    {
        _isSeeded = false;
        _producedByThisRun = true;
        _lastDeployNote = null;
        _wrongDeployment = null;
        Provenance = DeployProvenance.ProducedByThisRun;

        // The last check ran before this step did, so it describes a world that no longer exists and is cleared.
        SetProbeEvidence(Array.Empty<string>());

        SetState(DeployStepState.Unconfirmed, status);
        IsEnabled = true;
    }

    // The verdict stays in Comments; outputs remain in the collapsed detail, one per line.
    public void MarkSucceeded(string summary, IReadOnlyDictionary<string, string> outputs)
    {
        MarkSucceeded(summary);

        SetDetails(outputs.Select(output => new DeployStepDetail(output.Key, output.Value)));
    }

    // The step ran and did not complete. ERROR immediately, because that much is already a verdict,
    // and the reason is kept so the confirmation that follows carries it too.
    public void MarkFailed(string status)
    {
        _isSeeded = false;
        _producedByThisRun = false;
        _lastDeployNote = $"deploy failed: {status}";
        Provenance = DeployProvenance.ReportedByThisRun;
        SetState(DeployStepState.Error, status);
        IsEnabled = true;
    }

    // The step decided not to act. Not a verdict about the resource, so the row goes back to
    // UNCONFIRMED and the confirmation decides; the reason it stood down rides along.
    public void MarkSkipped(string reason)
    {
        _isSeeded = false;
        _lastDeployNote = $"skipped: {reason}";
        Provenance = DeployProvenance.DecidedByThisRun;
        SetState(DeployStepState.Unconfirmed, reason);
        IsEnabled = true;
    }

    // A manual step ran and the work a person has to do is not done yet. Not MarkFailed, because nothing failed: the step looked, and the number is not there yet.
    // Shaped like MarkSkipped, because neither is a verdict about the resource and both hand off to the confirmation that follows.
    public void MarkAwaitingPerson(string reason)
    {
        _isSeeded = false;
        _lastDeployNote = $"awaiting a person: {reason}";
        Provenance = DeployProvenance.AwaitingPerson;
        SetState(DeployStepState.Unconfirmed, reason);
        IsEnabled = true;
    }

    // Never ran, because something it depends on failed. This step did not fail, so the confirmation says whether the resource is there and the blocking step is named alongside.
    public void MarkNotAttempted(string reason)
    {
        _isSeeded = false;
        _lastDeployNote = $"not attempted: {reason}";
        Provenance = string.Empty;
        SetState(DeployStepState.Unconfirmed, reason);
        IsEnabled = true;
    }

    // A row this run is about to act on stops showing the last run's result, which would otherwise read as this run's.
    private void ClearPreviousResult()
    {
        if (LastResult is null && Details.Count == 0 && ProbeEvidence.Count == 0)
            return;

        LastResult = null;
        SetDetails(Array.Empty<DeployStepDetail>());
        SetProbeEvidence(Array.Empty<string>());
        RaiseResultDependents();
    }

    // Joins a verdict to the notes that explain it, dropping absent ones: what Azure says first, then why we might have expected it.
    private static string Compose(string verdict, params string?[] notes)
    {
        var parts = new List<string> { verdict };

        parts.AddRange(notes.Where(note => !string.IsNullOrWhiteSpace(note))!);

        return string.Join(" - ", parts);
    }

    private void SetState(DeployStepState state, string status)
    {
        _state = state;
        _isChecking = false;
        Status = status;
        RaiseStateDependents();
    }

    // Every property that reads _state or _isChecking, in one place, so adding a property that reads them is a single edit that cannot be half-applied.
    // WasProducedByThisRun is in the list because the methods that write _state write it too, not because a binding needs it today.
    private void RaiseStateDependents()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(BadgeState));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(Comments));
        OnPropertyChanged(nameof(CommentsTooltip));
        OnPropertyChanged(nameof(WasProducedByThisRun));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    // Every section feeds HasDetail, so a change to any of them re-reads the chevron and both detail visibilities with it.
    private void OnDetailChanged()
    {
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(ExpanderVisibility));
        OnPropertyChanged(nameof(NoDetailVisibility));
        OnPropertyChanged(nameof(DetailVisibility));
    }
}
