using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Which rows the Deploy tree shows while typing in the filter box: a row survives if it or anything beneath it matches, kept as context at its own indent.
// No child is kept for its parent, and the interface keeps DeployStepRow's WinUI types out of eve-tests.
public interface IFilterableRow<T> where T : IFilterableRow<T>
{
    // The columns a person can read and nothing else, so a match always has a visible reason to be on screen.
    IEnumerable<string> SearchableFields { get; }

    IEnumerable<T> FilterChildren { get; }
}

public static class DeployRowFilter
{
    // Case-insensitive ordinal substring, because a filter box is a scanning tool and every value is a name, a type or a clock.
    public static bool Matches<T>(T row, string? term) where T : IFilterableRow<T>
    {
        ArgumentNullException.ThrowIfNull(row);

        if (string.IsNullOrWhiteSpace(term))
            return true;

        string trimmed = term.Trim();

        return row.SearchableFields.Any(field =>
            !string.IsNullOrEmpty(field) &&
            field.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    // True if this row matches, or anything beneath it does.
    public static bool Survives<T>(T row, string? term) where T : IFilterableRow<T>
    {
        ArgumentNullException.ThrowIfNull(row);

        if (string.IsNullOrWhiteSpace(term))
            return true;

        return Matches(row, term) || row.FilterChildren.Any(child => Survives(child, term));
    }

    // The flattened, depth-first list the tree should draw for this term.
    // An empty or whitespace term returns every row unchanged, so clearing the filter restores the tree by construction.
    public static IReadOnlyList<T> Apply<T>(IEnumerable<T> roots, string? term) where T : IFilterableRow<T>
    {
        ArgumentNullException.ThrowIfNull(roots);

        var kept = new List<T>();

        foreach (T root in roots)
            Walk(root, term, kept);

        return kept;
    }

    private static void Walk<T>(T row, string? term, List<T> kept) where T : IFilterableRow<T>
    {
        if (!Survives(row, term))
            return;

        kept.Add(row);

        foreach (T child in row.FilterChildren)
            Walk(child, term, kept);
    }
}
