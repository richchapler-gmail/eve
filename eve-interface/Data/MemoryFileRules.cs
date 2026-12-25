using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace maas.Data;

// What a memory file may be called and how big a piece of one may travel, checked before Hearth is asked and again by Hearth, which trusts no request.
public static class MemoryFileRules
{
    public const int MostCharactersWritten = 60_000;
    public const int MostCharactersRead = 60_000;
    public const int MostParts = 100;

    // No mark at the front, and an unpaired half of a character refused rather than changed, so a file's bytes are its text's and nothing else.
    public static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Windows gives these names to devices whatever follows the dot.
    private static readonly string[] Devices = ["con", "prn", "aux", "nul"];

    // Lowercase letters and hyphens, then .md: no folder, no drive and no dot but the one.
    public static bool IsName(string? name)
        => name is { Length: >= 4 and <= 44 } && name.EndsWith(".md", StringComparison.Ordinal) && char.IsAsciiLetterLower(name[0])
            && name[..^3].All(letter => char.IsAsciiLetterLower(letter) || letter == '-') && !Devices.Contains(name[..^3], StringComparer.Ordinal);

    public static string Name(JsonObject body)
        => Text(body, HearthWork.NameField) is var name && IsName(name) ? name
            : throw new ArgumentException($"{HearthWork.NameField} is a memory file's plain name, lowercase letters and hyphens and .md, such as pets.md.");

    public static string Text(JsonObject body, string field)
        => body[field] is not JsonValue value ? "" : value.TryGetValue(out string? text) ? text.Trim() : throw new ArgumentException($"{field} is text.");

    public static int Number(JsonObject body, string field, int whenLeftOut)
        => body[field] is null ? whenLeftOut
            : body[field] is JsonValue value && value.TryGetValue(out int number) && number is >= 1 and <= MostParts ? number
            : throw new ArgumentException($"{field} is a whole number from 1 to {MostParts}.");

    public static string Sha(JsonObject body, string field)
        => Text(body, field) is { Length: 64 } sha && sha.All(char.IsAsciiHexDigitLower) ? sha
            : throw new ArgumentException($"{field} is the whole file's SHA-256 over its UTF-8 bytes, 64 lowercase hexadecimal digits.");

    // One part of a file on its way in: some words, no more than a part may hold, and one of the parts the file is in.
    public static void CheckPart(string text, int part, int parts)
    {
        if (text.Length == 0)
            throw new ArgumentException($"{HearthWork.TextField} is this part's words; a memory file is never emptied.");
        if (text.Length > MostCharactersWritten)
            throw new ArgumentException($"{HearthWork.TextField} is {text.Length:N0} characters and a part holds at most {MostCharactersWritten:N0}; send the file in {HearthWork.PartsField}.");
        if (part > parts)
            throw new ArgumentException($"{HearthWork.PartField} is {part} of {parts}.");
    }

    // The text in pieces of at most this many characters, never cut inside one character that takes two; an empty text is one empty piece.
    public static IReadOnlyList<string> Split(string text, int most)
    {
        var pieces = new List<string>();
        for (int at = 0; at < text.Length;)
        {
            int length = Math.Min(most, text.Length - at);
            if (at + length < text.Length && char.IsHighSurrogate(text[at + length - 1]))
                length--;
            pieces.Add(text.Substring(at, length));
            at += length;
        }
        return pieces.Count == 0 ? [""] : pieces;
    }
}
