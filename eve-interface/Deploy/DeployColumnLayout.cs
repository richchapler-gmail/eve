using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;


namespace maas.Deploy;

// Column widths for the Deploy tree, decided once for the whole list, because each row is its own Grid and an Auto column would size to one row.
// Text is estimated rather than measured so the rule runs in a test, and every column's floor is at least the width of its heading.
public sealed class DeployColumnLayout : INotifyPropertyChanged
{
    // Status is as wide as the widest badge drawn in it, so Comments keeps the rest.

    // The last column holds each row's expand chevron, at its right as the menu's groups show it, and the check box moved to the row's left.
    public const double ExpandColumnWidth = 32;
    public const int ExpandColumn = 5;

    // ColumnSpacing on the row grid, times the five gaps between six columns.
    public const double ColumnSpacing = 8;
    public const int ColumnGaps = 5;

    // The heading determines the floor; these two columns otherwise fit their contents.
    public const double DependentsMinimum = 110;

    // A minimum for Comments; it gets all remaining width when the window allows it.
    public const double CommentsMinimum = 140;

    // One level of tree indent, the margin DeployTreeEntry.BoxMargin puts before a nested box.
    public const double IndentPerLevel = 18;

    // The MANUAL badge sits to the right of the resource type inside the same cell.
    public const double ManualBadgeWidth = 62;

    // The check box sits before the resource type on every row, its 20-pixel box and the 6 after it, so siblings line up.
    public const double SelectionBoxWidth = 26;

    // A row's box edge, its 1-pixel border and 8 of padding; the check box stands outside the box by this much and the box starts after it.
    public const double BoxEdgeWidth = 9;
    public const double SelectionLeadWidth = BoxEdgeWidth + SelectionBoxWidth;

    // Segoe UI's average advance at the sizes the list uses, rounded up. Resource Type is 12px
    // SemiBold; every other column is 11px regular.
    public const double ResourceTypeCharacterWidth = 7.1;
    public const double CellCharacterWidth = 6.2;

    // The heading row is 11px SemiBold.
    public const double HeadingCharacterWidth = 6.6;

    public const string ResourceTypeHeading = "Resource Type";
    public const string NameHeading = "Name";
    public const string DependentsHeading = "Parents | Children";
    public const string CommentsHeading = "Comments";
    public const string StatusHeading = "Status";

    // A badge is its border and padding, a glyph, a gap and an upper-case label; while it is busy the ring stands in the glyph's place and is
    // this much wider than it. See Themes/Generic.xaml.
    public const double BadgeFrameWidth = 30;
    public const double BadgeCharacterWidth = 7.7;
    public const double BadgeSpinnerWidth = 4;

    private double _resourceTypeWidth = Estimate(ResourceTypeHeading, HeadingCharacterWidth);
    private double _nameWidth = Estimate(NameHeading, HeadingCharacterWidth);
    private double _dependentsWidth = DependentsMinimum;
    private double _commentsWidth = CommentsMinimum;
    private double _statusWidth = Estimate(StatusHeading, HeadingCharacterWidth);
    private double _detailWidth = DetailWidthOf(
        Estimate(ResourceTypeHeading, HeadingCharacterWidth),
        Estimate(NameHeading, HeadingCharacterWidth),
        DependentsMinimum,
        CommentsMinimum,
        Estimate(StatusHeading, HeadingCharacterWidth));

    public int ExpandColumnIndex => ExpandColumn;

    public bool SelectionBoxVisible => true;

    public double ResourceTypeWidth
    {
        get => _resourceTypeWidth;
        private set => Set(ref _resourceTypeWidth, value);
    }

    public double NameWidth
    {
        get => _nameWidth;
        private set => Set(ref _nameWidth, value);
    }

    public double DependentsWidth
    {
        get => _dependentsWidth;
        private set => Set(ref _dependentsWidth, value);
    }

    // Name and Parents | Children read as one line, "evevault (1 | 6)", across both columns and the gap between.
    public double NameAndDependentsWidth => NameAndDependents(NameWidth, DependentsWidth);

    public static double NameAndDependents(double nameWidth, double dependentsWidth) => nameWidth + ColumnSpacing + dependentsWidth;

    public double CommentsWidth
    {
        get => _commentsWidth;
        private set => Set(ref _commentsWidth, value);
    }

    public double StatusWidth
    {
        get => _statusWidth;
        private set => Set(ref _statusWidth, value);
    }

    // Every column, which is what the row's detail spans; a fixed width, so its text wraps instead of widening the row's Auto columns.
    public double DetailWidth
    {
        get => _detailWidth;
        private set => Set(ref _detailWidth, value);
    }

    // A row's detail starts under its own indent, so it gives up that much width on the left and keeps the same right edge.
    public static double IndentedDetailWidth(double detailWidth, int depth)
        => Math.Max(0, detailWidth - (depth * IndentPerLevel));

    // A row's box starts under its own indent, so its type cell gives up that much and every column after it still lines up with the header.
    public static double IndentedResourceTypeWidth(double resourceTypeWidth, int depth)
        => Math.Max(0, resourceTypeWidth - (depth * IndentPerLevel));

    public static double DetailWidthOf(double resourceType, double name, double dependents, double comments, double status)
        => resourceType + name + dependents + comments + status + ExpandColumnWidth + (ColumnSpacing * ColumnGaps);

    // What the columns that size to content cannot have, because the checkbox and the gaps already use it.
    public static double FixedWidth(double padding)
        => ExpandColumnWidth + (ColumnSpacing * ColumnGaps) + padding;

    // One badge's width; an empty label is no badge.
    public static double BadgeWidth(string? label, bool busy)
        => string.IsNullOrEmpty(label) ? 0 : Math.Ceiling(BadgeFrameWidth + (label.Length * BadgeCharacterWidth) + (busy ? BadgeSpinnerWidth : 0));

    public static double Estimate(string? text, double characterWidth)
        => string.IsNullOrEmpty(text) ? 0 : Math.Ceiling(text.Length * characterWidth);

    // What one row needs in its Resource Type cell: the indent it is drawn at, the type name, and
    // the MANUAL badge when it carries one.
    public static double ResourceTypeNeed(int depth, string? resourceType, bool isManual)
        => (depth * IndentPerLevel)
           + SelectionLeadWidth
           + Estimate(resourceType, ResourceTypeCharacterWidth)
           + (isManual ? ManualBadgeWidth : 0);

    // Resource Type, Name and Status fit their content, Dependents stays narrow, and Comments uses the remaining width.
    public void Measure(IEnumerable<DeployColumnCell> cells, double available, double padding)
    {
        ArgumentNullException.ThrowIfNull(cells);

        var rows = cells as IReadOnlyList<DeployColumnCell> ?? cells.ToArray();

        double resourceTypeWidth = Math.Max(
            Estimate(ResourceTypeHeading, HeadingCharacterWidth),
            rows.Count == 0 ? 0 : rows.Max(row => ResourceTypeNeed(row.Depth, row.ResourceType, row.IsManual)));
        double nameWidth = Math.Max(
            Estimate(NameHeading, HeadingCharacterWidth),
            rows.Count == 0 ? 0 : rows.Max(row => Estimate(row.Name, CellCharacterWidth)));
        double dependentsWidth = Math.Max(
            DependentsMinimum,
            Estimate(DependentsHeading, HeadingCharacterWidth));
        double statusWidth = Math.Max(
            Estimate(StatusHeading, HeadingCharacterWidth),
            rows.Count == 0 ? 0 : rows.Max(row => BadgeWidth(row.StatusLabel, row.StatusBusy)));
        double commentsWidth = Math.Max(
            Math.Max(CommentsMinimum, Estimate(CommentsHeading, HeadingCharacterWidth)),
            available - FixedWidth(padding) - resourceTypeWidth - nameWidth - dependentsWidth - statusWidth);

        ResourceTypeWidth = resourceTypeWidth;
        NameWidth = nameWidth;
        DependentsWidth = dependentsWidth;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameAndDependentsWidth)));
        StatusWidth = statusWidth;
        CommentsWidth = commentsWidth;
        DetailWidth = DetailWidthOf(resourceTypeWidth, nameWidth, dependentsWidth, commentsWidth, statusWidth);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref double field, double value, [CallerMemberName] string? name = null)
    {
        // Rounded before the comparison, because a width that changes by a hundredth of a pixel
        // redraws every row in the list for no visible reason.
        double rounded = Math.Round(value, 1);

        if (Math.Abs(field - rounded) < 0.05)
            return;

        field = rounded;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

// One row's contribution to the measurement, with nothing on it that needs a window.
public readonly record struct DeployColumnCell(
    int Depth,
    string? ResourceType,
    bool IsManual,
    string? Name,
    string? Dependents,
    string? Comments,
    string? StatusLabel = null,
    bool StatusBusy = false);