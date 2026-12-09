using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;


namespace maas.Deploy;

public sealed record DeployDependencyRow(string Id, string Title, string? ParentId, string? AlsoRequires, string? RequiredBy);

public sealed class DeploySelection : INotifyPropertyChanged
{
    private bool _selected;
    private bool? _lastChecked = false;
    private DeploySelection? _parent;
    private IReadOnlyList<DeploySelection> _children = Array.Empty<DeploySelection>();

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<DeploySelection> Children => _children;

    // Aggregation describes the subtree; only Selected authorizes this row to execute.
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;

            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            NotifyChecked();
        }
    }

    public bool? IsChecked
    {
        get => _children.All(child => child.IsChecked == _selected) ? _selected : null;
        set
        {
            if (value is not bool selected)
                return;

            Selected = selected;
            foreach (var child in _children)
                child.IsChecked = selected;
        }
    }

    public DeploySelection WithChildren(params DeploySelection[] children)
    {
        ArgumentNullException.ThrowIfNull(children);
        var unique = new HashSet<DeploySelection>();
        foreach (var child in children)
        {
            ArgumentNullException.ThrowIfNull(child);
            if (!unique.Add(child))
                throw new ArgumentException("A selection cannot contain the same child twice.", nameof(children));
            if (child._parent != null && child._parent != this)
                throw new ArgumentException("A selection already belongs to another parent.", nameof(children));
            for (var ancestor = this; ancestor != null; ancestor = ancestor._parent)
                if (child == ancestor)
                    throw new ArgumentException("Selection children cannot form a cycle.", nameof(children));
        }

        foreach (var child in _children)
        {
            child.PropertyChanged -= ChildChanged;
            child._parent = null;
        }

        _children = Array.AsReadOnly(children.ToArray());
        foreach (var child in _children)
        {
            child._parent = this;
            child.PropertyChanged += ChildChanged;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Children)));
        NotifyChecked();
        return this;
    }

    private void ChildChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(IsChecked))
            NotifyChecked();
    }

    private void NotifyChecked()
    {
        bool? current = IsChecked;
        if (_lastChecked == current)
            return;

        _lastChecked = current;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
    }

    public static bool? AllChecked(IEnumerable<DeploySelection> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var values = roots.Select(root => root.IsChecked).ToArray();
        if (values.Length == 0)
            return false;
        return values.All(value => value == values[0]) ? values[0] : null;
    }

    // A row the last tree did not have, such as a model step that appears once settings load, takes its parent's tick,
    // or at the top level whether everything was ticked, so Select all still means all after the tree is rebuilt.
    public static bool Restored(bool? previous, bool? parentSelected, bool everythingWasSelected)
        => previous ?? parentSelected ?? everythingWasSelected;

    public static void SetAll(IEnumerable<DeploySelection> roots, bool selected)
    {
        ArgumentNullException.ThrowIfNull(roots);
        foreach (var root in roots)
            root.IsChecked = selected;
    }

    public static IReadOnlyList<T> CaptureSelected<T>(IEnumerable<T> orderedRows, Func<T, DeploySelection> selection)
    {
        ArgumentNullException.ThrowIfNull(orderedRows);
        ArgumentNullException.ThrowIfNull(selection);
        return Array.AsReadOnly(orderedRows.Where(row => selection(row).Selected).ToArray());
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Dependencies(IEnumerable<DeployDependencyRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ordered = rows.ToArray();
        var byId = ordered.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var byTitle = ordered.GroupBy(row => row.Title, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var dependencies = ordered.ToDictionary(row => row.Id, _ => new List<string>(), StringComparer.Ordinal);

        void Add(string dependent, string prerequisite)
        {
            if (dependent == prerequisite)
                throw new ArgumentException($"Deploy row '{dependent}' depends on itself.", nameof(rows));
            if (!dependencies[dependent].Contains(prerequisite, StringComparer.Ordinal))
                dependencies[dependent].Add(prerequisite);
        }

        foreach (var row in ordered)
        {
            if (row.ParentId != null)
            {
                if (!byId.ContainsKey(row.ParentId))
                    throw new ArgumentException($"Unknown parent '{row.ParentId}' for '{row.Id}'.", nameof(rows));
                Add(row.Id, row.ParentId);
            }

            foreach (string title in Split(row.AlsoRequires))
                Add(row.Id, Resolve(title, row, reverse: false).Id);
        }

        foreach (var row in ordered)
            foreach (string title in Split(row.RequiredBy))
                Add(Resolve(title, row, reverse: true).Id, row.Id);

        DeployDependencyRow Resolve(string title, DeployDependencyRow source, bool reverse)
        {
            if (!byTitle.TryGetValue(title, out var candidates))
                throw new ArgumentException($"Unknown dependency title '{title}' for '{source.Id}'.", nameof(rows));
            if (candidates.Length == 1)
                return candidates[0];

            // A direct prerequisite declaration disambiguates a reverse edge, never title order.
            var contextual = reverse
                ? candidates.Where(candidate => Split(candidate.AlsoRequires).Contains(source.Title, StringComparer.OrdinalIgnoreCase)).ToArray()
                : candidates.Where(candidate => candidate.Id == source.ParentId).ToArray();
            if (contextual.Length == 1)
                return contextual[0];

            throw new ArgumentException($"Ambiguous dependency title '{title}' for '{source.Id}' ({string.Join(", ", candidates.Select(candidate => candidate.Id))}).", nameof(rows));
        }

        return dependencies.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.AsReadOnly(), StringComparer.Ordinal);
    }

    // A row that ran and was confirmed has nothing left to do, nor does one whose proof only a deploy gives, once it has deployed;
    // anything else stays ticked for the next run.
    public static bool UntickAfterRun(DeployStepState state, bool succeeded)
        => succeeded && (state is DeployStepState.Confirmed or DeployStepState.NotProven);


    // True while any row this one depends on, directly or through another, has not finished; such a row is not started yet.
    public static bool WaitsOnUnfinished(
        string stepId,
        IReadOnlyDictionary<string, IReadOnlyList<string>> directory,
        IReadOnlySet<string> unfinishedIds)
    {
        if (!directory.ContainsKey(stepId))
            throw new ArgumentException($"Unknown deploy row '{stepId}'.", nameof(stepId));

        var visited = new HashSet<string>(StringComparer.Ordinal) { stepId };
        var waiting = new Stack<string>(directory[stepId]);
        while (waiting.Count > 0)
        {
            string dependency = waiting.Pop();
            if (!visited.Add(dependency))
                continue;
            if (unfinishedIds.Contains(dependency))
                return true;
            if (directory.TryGetValue(dependency, out var further))
                foreach (string next in further)
                    waiting.Push(next);
        }

        return false;
    }

    private static IEnumerable<string> Split(string? titles)
        => (titles ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string? BlockingReason(
        string stepId,
        IReadOnlyDictionary<string, IReadOnlyList<string>> directory,
        IReadOnlySet<string> selectedIds,
        IReadOnlySet<string> succeededIds,
        IReadOnlySet<string> failedIds,
        IReadOnlyDictionary<string, string> titles,
        IReadOnlyDictionary<string, string>? pending = null)
    {
        if (!directory.ContainsKey(stepId))
            throw new ArgumentException($"Unknown deploy row '{stepId}'.", nameof(stepId));

        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? Find(string id)
        {
            if (!visited.Add(id))
                return null;
            foreach (string dependency in directory[id])
            {
                string title = titles.TryGetValue(dependency, out var name) ? name : dependency;
                // A dependency that is waiting on something says what, so the row below does not read as if it had failed.
                if (failedIds.Contains(dependency))
                    return pending != null && pending.TryGetValue(dependency, out var waitingFor)
                        ? $"waiting on {title} ({waitingFor})"
                        : $"{title} failed";
                if (succeededIds.Contains(dependency))
                    continue;

                string? ancestor = Find(dependency);
                if (ancestor != null)
                    return ancestor;
                return selectedIds.Contains(dependency)
                    ? $"Waiting for {title}; it has not succeeded"
                    : $"{title} not selected and has not succeeded";
            }
            return null;
        }

        return Find(stepId);
    }
}
