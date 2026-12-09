using System;
using System.Collections.Generic;
using System.Linq;
using maas.Controls;


namespace maas.Deploy;

// What the Deploy tree draws: each row under its tree parent, mirrored under every other row it needs, roots expanded, the rest collapsed until the person expands them.
// eve-documentation/DECISIONS.md#decision-a-deploy-row-shows-under-everything-it-needs
public static class DeployTreeCollapse
{
    // A mirror is the same row seen from another parent, drawn faint with nothing under it, so the list stays finite and a row's count matches
    // what expanding it draws; a filter keeps a row if it, a row under it or a mirror matches. eve-documentation/DECISIONS.md#decision-the-deploy-tree-expands-and-collapses-only-when-rich-presses
    public static IReadOnlyList<(T Row, int Depth, bool IsMirror)> Flatten<T>(
        IEnumerable<T> roots,
        Func<T, IEnumerable<T>> children,
        Func<T, IEnumerable<T>> mirrors,
        Func<T, bool> childrenShown,
        Func<T, bool>? matches)
    {
        var drawn = new List<(T, int, bool)>();

        bool Survives(T row) => matches!(row) || children(row).Any(Survives) || mirrors(row).Any(matches!);

        void Visit(T row, int depth)
        {
            if (matches is not null && !Survives(row))
                return;

            drawn.Add((row, depth, false));
            if (matches is null && !childrenShown(row))
                return;

            foreach (T child in children(row))
                Visit(child, depth + 1);
            foreach (T mirror in mirrors(row))
            {
                if (matches is null || matches(mirror))
                    drawn.Add((mirror, depth + 1, true));
            }
        }

        foreach (T root in roots)
            Visit(root, 0);
        return drawn;
    }

    // A row at the top of the tree shows no repeats beneath it, since it opens on its own and a faint repeat there reads as a stray row.
    public static IReadOnlyList<T> MirrorsShown<T>(T? parent, IReadOnlyList<T> mirrors) where T : class => parent is null ? [] : mirrors;

    // "RUNNING · 2": the busiest state's label and how many rows, the collapsed one included, are in it.
    public static string CollapsedBadgeText(string label, int count) => $"{label} · {count}";

    // Every state among the row and the rows hidden beneath it, busiest first, each with its count, so a collapsed row shows all its work and what is done;
    // empty when nothing is in flight or waiting, so a settled collapsed row shows its own badge.
    public static IReadOnlyList<(BadgeState State, int Count)> CollapsedCounts(BadgeState own, IEnumerable<BadgeState> beneath)
    {
        var rows = beneath.Prepend(own).ToArray();
        return rows.Any(state => BadgeRollup.Rank(state) > 0) ? BadgeRollup.Counts(rows) : [];
    }

    // "RUNNING: 1 · PENDING: 1 · CONFIRMED: 7": the counts as every page writes them.
    public static string CollapsedCountsText(IEnumerable<(string Label, int Count)> counts) => BadgeRollup.CountsText(counts);

    // Which rows open on their own: a root, so the resource group shows the resources directly under it and the app registration shows itself.
    // Every row deeper down starts collapsed, tables, secrets and role assignments with it, and a mirror is only ever drawn under an open row.
    // Decided by depth, never by a list of names, so a new resource under the group is a primary row without anyone adding it.
    public static bool OpensByDefault(int depth) => depth == 0;

    // The rows mirrored under each row: every row that needs it and is not already drawn beneath it, so a row needing one of its own ancestors gets no mirror.
    // A mirror under an ancestor sat after that ancestor's own rows, which for the resource group read as a stray row at the bottom of the tree.
    public static IReadOnlyDictionary<T, IReadOnlyList<T>> Mirrors<T>(
        IReadOnlyList<T> rows,
        Func<T, string> id,
        Func<T, T?> parent,
        IReadOnlyDictionary<string, IReadOnlyList<string>> directory)
        where T : class
    {
        var byId = rows.ToDictionary(id, StringComparer.Ordinal);
        var mirrors = rows.ToDictionary(row => row, _ => new List<T>());

        bool IsAncestor(T host, T row)
        {
            for (T? above = parent(row); above is not null; above = parent(above))
                if (ReferenceEquals(above, host))
                    return true;
            return false;
        }

        foreach (T row in rows)
        {
            foreach (string prerequisite in directory.TryGetValue(id(row), out var needs) ? needs : [])
            {
                if (byId.TryGetValue(prerequisite, out var host) && !ReferenceEquals(host, row) && !IsAncestor(host, row) && !mirrors[host].Contains(row))
                    mirrors[host].Add(row);
            }
        }

        return mirrors.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<T>)pair.Value);
    }
}

// What the person expanded or collapsed on the Deploy tree, by step id, kept by the window so a reseed that builds new rows keeps it until the app restarts.
// eve-documentation/DECISIONS.md#decision-the-deploy-tree-expands-and-collapses-only-when-rich-presses
public sealed class DeployTreeCollapseChoices
{
    private readonly Dictionary<string, bool> _shown = new(StringComparer.Ordinal);

    // What the person chose, else the row's default by depth; nothing else expands or collapses a row.
    public bool AreChildrenShown(string stepId, int depth) => _shown.TryGetValue(stepId, out bool shown) ? shown : DeployTreeCollapse.OpensByDefault(depth);

    public void Choose(string stepId, bool shown) => _shown[stepId] = shown;
}
