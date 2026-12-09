using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The instructions line a Packed Prompt carries, "Instructions: You are eve. | End the answer once it is answered.", read apart from the rest so
// the Transcript page can show each instruction as a pill and the rest as text.
public static class PackedInstructions
{
    public const string Label = "Instructions: ";
    public const string Separator = " | ";

    // Each instruction on the line, in the order packed; none when the prompt carries no instructions line.
    public static IReadOnlyList<string> Of(string? packedPrompt)
        => Line(packedPrompt) is { } line
            ? line[Label.Length..].Split(Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [];

    // The Packed Prompt without its instructions line, so the pills are not said twice.
    public static string Without(string? packedPrompt)
    {
        var lines = (packedPrompt ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        return string.Join("\n", lines.Where(line => !line.TrimStart().StartsWith(Label, StringComparison.Ordinal))).Trim('\n');
    }

    private static string? Line(string? packedPrompt)
        => (packedPrompt ?? string.Empty).Replace("\r\n", "\n").Split('\n').Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(Label, StringComparison.Ordinal));
}
