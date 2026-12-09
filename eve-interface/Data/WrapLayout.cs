using System;
using System.Collections.Generic;

namespace maas.Data;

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
}
