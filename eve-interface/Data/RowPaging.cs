using System;

namespace maas.Data;

// How many rows a Logs page holds: as many whole rows as the list's height takes, so no row runs past the fold; Transcript shows one turn a page.
public static class RowPaging
{
    // A log row's height before one has been measured: one line of text and its padding.
    public const double EstimatedLogRowHeight = 26;

    // The page shown before the list has a height to measure.
    public const int UnmeasuredPageSize = 5;

    public static int RowsThatFit(double listHeight, double rowHeight, int maximum)
    {
        if (listHeight <= 0 || rowHeight <= 0)
            return Math.Clamp(UnmeasuredPageSize, 1, Math.Max(1, maximum));

        return Math.Clamp((int)Math.Floor(listHeight / rowHeight), 1, Math.Max(1, maximum));
    }

    // What the pager says: the rows on screen, newest first, numbered from the newest.
    public static string RowsShown(int skip, int count)
        => count <= 0 ? "No rows" : $"Rows {skip + 1}–{skip + count}";
}
