using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace eve.Data;

// The recalled turns of a packed prompt as one Markdown table, a row per side of each turn, written by Enrich and read back by the screens.
// eve-documentation/DECISIONS.md#decision-the-packed-prompt-is-markdown-with-recalled-turns-in-a-table
public static class PackedTable
{
    public const string Header = "| When | Who | Said |";
    public const string Rule = "| --- | --- | --- |";

    private static readonly Regex UnescapedPipe = new(@"(?<!\\)\|", RegexOptions.Compiled);

    // A cell is one line, and a pipe in it is escaped so her own text never becomes a column.
    public static string Cell(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("|", "\\|", StringComparison.Ordinal);

    public static string Row(string when, string who, string said) => $"| {Cell(when)} | {Cell(who)} | {Cell(said)} |";

    public static bool Holds(string? packedPrompt) => (packedPrompt ?? string.Empty).Contains(Header, StringComparison.Ordinal);

    public static bool IsTableLine(string line) => line.TrimStart().StartsWith('|');

    // Each row under the header, in order, as when, who and what was said, its escaped pipes restored; nothing when the prompt holds no table.
    public static IReadOnlyList<(string When, string Who, string Said)> Rows(string? packedPrompt)
    {
        if (!Holds(packedPrompt))
            return [];

        var lines = packedPrompt!.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        int start = Array.FindIndex(lines, line => line.Trim() == Header);
        var rows = new List<(string, string, string)>();
        foreach (string line in lines.Skip(start + 1).TakeWhile(IsTableLine))
        {
            if (line.Trim() == Rule)
                continue;
            var cells = UnescapedPipe.Split(line.Trim()).Skip(1).SkipLast(1).Select(cell => cell.Trim().Replace("\\|", "|", StringComparison.Ordinal)).ToArray();
            if (cells.Length == 3)
                rows.Add((cells[0], cells[1], cells[2]));
        }
        return rows;
    }

    // The packed prompt with its table written as a line per row, "when · who: said", for a reader that would see the table as raw pipes.
    public static string AsPlainLines(string packedPrompt)
    {
        if (!Holds(packedPrompt))
            return packedPrompt;
        var lines = packedPrompt.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        int start = lines.FindIndex(line => line.Trim() == Header);
        int end = start;
        while (end < lines.Count && IsTableLine(lines[end]))
            end++;
        var plain = Rows(packedPrompt).Select(row => $"{row.When} · {row.Who}: {row.Said}");
        return string.Join("\n", lines.Take(start).Append("Remembered").Concat(plain).Concat(lines.Skip(end)));
    }

    // The packed prompt with its table taken out, for a reader shown the recalled turns another way.
    public static string WithoutTable(string packedPrompt)
    {
        if (!Holds(packedPrompt))
            return packedPrompt;
        var lines = packedPrompt.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        int start = lines.FindIndex(line => line.Trim() == Header);
        int end = start;
        while (end < lines.Count && IsTableLine(lines[end]))
            end++;
        return string.Join("\n", lines.Take(start).Concat(lines.Skip(end))).TrimEnd();
    }

    // A row as the screens draw it, the same header the line-per-part prompt used before the table.
    public static string AsLine((string When, string Who, string Said) row) => $"**{row.When}, {row.Who} said**: {row.Said}";
}
