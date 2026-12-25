using System;
using System.Linq;
using maas.Deploy;

namespace maas.Data;

// How a line of work is titled everywhere: a category from SubjectIcons' list, a colon and at most four words, "Security: Your Press Only"; what it does
// for the person is the sentence beneath, the first line of its description. decision-every-line-opens-with-a-category-and-a-few-words
public static class ShortTitle
{
    public const int MostWords = 4;

    // The category a title opens with, as the list spells it, and the words after it; no category when it opens with anything else.
    public static (string Header, string Words) Read(string title)
    {
        int colon = title.IndexOf(':', StringComparison.Ordinal);
        string? header = colon <= 0 ? null : SubjectIcons.Words.FirstOrDefault(word => word.Equals(title[..colon].Trim(), StringComparison.OrdinalIgnoreCase));
        return header is null ? (string.Empty, title.Trim()) : (header, title[(colon + 1)..].Trim());
    }

    // Why a title will not do, naming the list, or null when it will.
    public static string? Refusal(string title)
    {
        var (header, words) = Read(title);
        int count = words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return header.Length > 0 && count is >= 1 and <= MostWords ? null
            : $"a title is a category, a colon and at most {MostWords} words, such as Security: Your Press Only, and what it does for the person is the description's first line. The categories: {string.Join(", ", SubjectIcons.Words)}.";
    }
}
