using System;
using System.Collections.Generic;

namespace eve.Data;

// Apart from the panel so the wrap rule can be tested without a window; a pill wider than the line gets a
// line to itself, because a long phrase is the entry a person most needs to read and delete.
public static class WrapLayout
{
    public readonly record struct ItemPlacement(int Index, double X, double Y, double Width, double Height);

    public readonly record struct Arrangement(IReadOnlyList<ItemPlacement> Items, double Width, double Height);

    public static Arrangement Arrange(
        IReadOnlyList<(double Width, double Height)> items,
        double available,
        double columnGap,
        double rowGap)
    {
        var placed = new List<ItemPlacement>(items.Count);

        double x = 0, y = 0, lineHeight = 0, widest = 0;

        for (int index = 0; index < items.Count; index++)
        {
            (double width, double height) = items[index];

            // The first pill on a line never wraps, however wide it is: wrapping it would leave an
            // empty line above it and still not make it fit.
            if (x > 0 && x + width > available)
            {
                y += lineHeight + rowGap;
                x = 0;
                lineHeight = 0;
            }

            placed.Add(new ItemPlacement(index, x, y, width, height));

            x += width + columnGap;
            lineHeight = Math.Max(lineHeight, height);
            widest = Math.Max(widest, x - columnGap);
        }

        return new Arrangement(placed, widest, items.Count == 0 ? 0 : y + lineHeight);
    }

    // How many columns: as many as fit three of every four items whole, so short items share a line and a long one is cut, never fewer than
    // fewest, and never more than there are items.
    public static int ColumnsFor(IReadOnlyList<double> widths, double available, double columnGap, int fewest)
    {
        if (widths.Count == 0)
            return fewest;
        var sorted = new List<double>(widths);
        sorted.Sort();
        double mostFit = sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * 0.75) - 1)];
        int fit = (int)Math.Floor((available + columnGap) / (mostFit + columnGap));
        return Math.Max(fewest, Math.Min(fit, Math.Max(fewest, widths.Count)));
    }

    // The same width for every item, columns of them across the line, so items read as a grid and a long one is cut rather than given a line.
    public static double ColumnWidth(double available, int columns, double columnGap)
        => Math.Max(0, (available - columnGap * (columns - 1)) / columns);

    public static Arrangement InColumns(IReadOnlyList<double> heights, double available, int columns, double columnGap, double rowGap)
    {
        double width = ColumnWidth(available, columns, columnGap);
        var placed = new List<ItemPlacement>(heights.Count);
        double y = 0, lineHeight = 0;
        for (int index = 0; index < heights.Count; index++)
        {
            int column = index % columns;
            if (column == 0 && index > 0)
            {
                y += lineHeight + rowGap;
                lineHeight = 0;
            }
            placed.Add(new ItemPlacement(index, column * (width + columnGap), y, width, heights[index]));
            lineHeight = Math.Max(lineHeight, heights[index]);
        }
        return new Arrangement(placed, available, heights.Count == 0 ? 0 : y + lineHeight);
    }
}
