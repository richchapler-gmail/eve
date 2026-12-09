using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using maas.Controls;


namespace maas.Deploy;

// One place a row is drawn in the Deploy tree: the row itself, how deep it sits there, and whether this is a mirror of it under another parent.
// The row carries the state, so every place it is drawn shows the same badge, detail and tick.
public sealed class DeployTreeEntry : INotifyPropertyChanged
{
    // Up while expanded and down while collapsed, at the row's right, as the menu's groups and the Trials page show them.
    private const string OpenGlyph = "\uE70E";
    private const string CollapsedGlyph = "\uE70D";

    private readonly IReadOnlyList<DeployStepRow> _hiddenBeneath;

    public DeployTreeEntry(DeployStepRow row, int depth, bool isMirror, bool? hasRowsBeneath = null, bool collapsed = false)
    {
        Row = row;
        Depth = depth;
        IsMirror = isMirror;
        HasRowsBeneath = hasRowsBeneath ?? row.HasRowsBeneath;
        Row.PropertyChanged += RowChanged;

        // Only a row collapsed in its own place hides rows; a mirror's children are drawn under its home row.
        _hiddenBeneath = collapsed && !isMirror ? [.. row.SelfAndDescendants().Skip(1)] : [];
        foreach (DeployStepRow hidden in _hiddenBeneath)
            hidden.PropertyChanged += HiddenChanged;
    }

    public DeployStepRow Row { get; }

    public int Depth { get; }

    public bool IsMirror { get; }

    // Whether opening this row would draw anything: its children or the faint repeats of rows that live elsewhere.
    public bool HasRowsBeneath { get; }

    // The whole box starts indented under its parent, as a nested box on the Trials page does, with room kept at the right and foot for its hanging
    // badge.
    public Thickness BoxMargin => new(Depth * DeployColumnLayout.IndentPerLevel, 0, BadgeOverhang, BadgeOverhang * 2);

    // The badge hangs this far past the box's right edge and its foot, half the gap below the box.
    public const double BadgeOverhang = 5;

    // The check box and the box's edge stand before the box, so the cell inside it is that much narrower and every later column stays under its heading.
    public double ResourceTypeCellWidth => Math.Max(0, DeployColumnLayout.IndentedResourceTypeWidth(Row.Columns.ResourceTypeWidth, Depth) - DeployColumnLayout.SelectionLeadWidth);

    // The detail starts where the row's type name starts, at the left of the box, which already stands past the check box and the indent.
    public Thickness DetailMargin => new(0, 2, 0, 8);

    public double DetailWidth => Math.Max(0, DeployColumnLayout.IndentedDetailWidth(Row.Columns.DetailWidth, Depth) - DeployColumnLayout.SelectionLeadWidth);

    // A mirror is never opened in place, so only the row in its own place collapses.
    public bool CanCollapse => !IsMirror && HasRowsBeneath;

    public double ExpandToggleOpacity => CanCollapse ? 0.7 : 0;

    public string ExpandGlyph => Row.AreChildrenShown ? OpenGlyph : CollapsedGlyph;

    // A repeat is a ghost line, faint and saying where the row lives, so it reads as the same row seen from here rather than a second one.
    public double EntryOpacity => IsMirror ? 0.4 : 1;

    public string? CommentsText => IsMirror ? $"a repeat; it lives under {Row.Parent?.ResourceTypeLabel ?? "the resource group"} {Row.Parent?.Name}".TrimEnd() : Row.Comments;

    public string MirrorNote => IsMirror ? $"Mirrored here; it lives under {Row.Parent?.ResourceTypeLabel ?? "the resource group"}" : Row.ResourceTypeTooltip;

    // A collapsed row speaks for the rows it hides, so it never reads CONFIRMED while a row beneath it is in trouble, running or waiting.
    private (BadgeState State, int Count) Badge
        => BadgeRollup.Read(Row.BadgeState, _hiddenBeneath.Select(hidden => hidden.BadgeState));

    public BadgeState BadgeState => Badge.State;

    public string? BadgeText
    {
        get
        {
            var counts = DeployTreeCollapse.CollapsedCounts(Row.BadgeState, _hiddenBeneath.Select(hidden => hidden.BadgeState));
            return counts.Count == 0
                ? Row.BadgeText
                : DeployTreeCollapse.CollapsedCountsText(counts.Select(item => (StatusBadge.LabelFor(item.State), item.Count)));
        }
    }

    public bool IsBusy => Badge is { Count: > 0, State: BadgeState.Running or BadgeState.Confirming } || Row.IsBusy;

    // Measured with the badge this entry draws, so the Status column fits a collapsed row's "1 RUNNING · 7 CONFIRMED" and not only the row's own word.
    public DeployColumnCell ColumnCell()
        => Row.ColumnCell(Depth) with
        {
            StatusLabel = string.IsNullOrWhiteSpace(BadgeText) ? StatusBadge.LabelFor(BadgeState) : BadgeText,
            StatusBusy = IsBusy
        };

    // The list is rebuilt on every expand, collapse and filter, so the old entries let go of their rows.
    public void Detach()
    {
        Row.PropertyChanged -= RowChanged;
        foreach (DeployStepRow hidden in _hiddenBeneath)
            hidden.PropertyChanged -= HiddenChanged;
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeployStepRow.DetailWidth) or nameof(DeployStepRow.Columns))
        {
            OnPropertyChanged(nameof(DetailWidth));
            OnPropertyChanged(nameof(ResourceTypeCellWidth));
        }
        if (e.PropertyName is nameof(DeployStepRow.AreChildrenShown))
            OnPropertyChanged(nameof(ExpandGlyph));
        if (e.PropertyName is nameof(DeployStepRow.Comments))
            OnPropertyChanged(nameof(CommentsText));
        HiddenChanged(sender, e);
    }

    private void HiddenChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeployStepRow.BadgeState) or nameof(DeployStepRow.BadgeText) or nameof(DeployStepRow.IsBusy))
        {
            OnPropertyChanged(nameof(BadgeState));
            OnPropertyChanged(nameof(BadgeText));
            OnPropertyChanged(nameof(IsBusy));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
