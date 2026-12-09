using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// One column's width as a table's columns are written, "190", "*", "2*" or "Auto".
public readonly record struct TableColumnWidth(double Value, TableColumnUnit Unit);

public enum TableColumnUnit { Pixel, Star, Auto }

// A table's columns written once as "190,80,*", so its heading and its rows read the same widths and never drift apart.
public static class TableColumnWidths
{
    public static IReadOnlyList<TableColumnWidth> Parse(string? widths)
    {
        var columns = new List<TableColumnWidth>();
        foreach (string part in (widths ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                columns.Add(new TableColumnWidth(1, TableColumnUnit.Auto));
            else if (part.EndsWith('*'))
                columns.Add(new TableColumnWidth(part.Length == 1 ? 1 : double.Parse(part[..^1], CultureInfo.InvariantCulture), TableColumnUnit.Star));
            else
                columns.Add(new TableColumnWidth(double.Parse(part, CultureInfo.InvariantCulture), TableColumnUnit.Pixel));
        }
        return columns;
    }
}
