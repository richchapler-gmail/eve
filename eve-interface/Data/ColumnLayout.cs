using System;
using System.Collections.Generic;

namespace maas.Data;

// Cards laid a fixed number to a row, left to right, each row as tall as its tallest card, so a row's edges line up; Channels' cards two to a row,
// Questions' three. The arithmetic lives here so a test can call it; maas.Controls.ColumnPanel only measures and arranges.
public static class ColumnLayout
{
    public readonly record struct ItemPlacement(int Index, double X, double Y, double Width, double Height);

    public readonly record struct Arrangement(IReadOnlyList<ItemPlacement> Items, double Height);

    public static double ColumnWidth(double available, double columnGap, int columns = 2)
        => Math.Max(0, (available - columnGap * (Math.Max(1, columns) - 1)) / Math.Max(1, columns));

    public static Arrangement Arrange(IReadOnlyList<double> heights, double available, double columnGap, int columns = 2, double rowGap = 0)
    {
        int across = Math.Max(1, columns);
        double column = ColumnWidth(available, columnGap, across);
        var placed = new List<ItemPlacement>(heights.Count);
        double y = 0;

        for (int first = 0; first < heights.Count; first += across)
        {
            int last = Math.Min(first + across, heights.Count);
            double rowHeight = 0;
            for (int index = first; index < last; index++)
                rowHeight = Math.Max(rowHeight, heights[index]);
            if (first > 0)
                y += rowGap;
            for (int index = first; index < last; index++)
                placed.Add(new ItemPlacement(index, (index - first) * (column + columnGap), y, column, rowHeight));
            y += rowHeight;
        }

        return new Arrangement(placed, y);
    }
}
