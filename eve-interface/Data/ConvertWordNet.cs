using System.Collections.Generic;

namespace maas.Data;

// WordNet's entries files, read line by line in their fixed shape: a word, then a type, then its senses and forms. A sense counts once for its
// word and type, and a form ("geese" under "goose") once for its word's type.
public static class ConvertWordNet
{
    private static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["n"] = "NOUN", ["v"] = "VERB", ["a"] = "ADJ", ["s"] = "ADJ", ["r"] = "ADV"
    };

    public static IReadOnlyList<PosTagEntry> Rows(IEnumerable<IEnumerable<string>> files) => LexiconRows.Count(Read(files));

    private static IEnumerable<(string, string, int)> Read(IEnumerable<IEnumerable<string>> files)
    {
        foreach (var file in files)
        {
            string? word = null, type = null, section = null;
            foreach (string raw in file)
            {
                string line = raw.TrimEnd('\r');
                string item = line.Trim();
                int indent = line.Length - line.TrimStart(' ').Length;
                if (item.Length == 0)
                    continue;
                if (indent == 0)
                    (word, type, section) = (line.EndsWith(':') ? Unquote(line[..^1]) : null, null, null);
                else if (indent == 2)
                    (type, section) = (Types.GetValueOrDefault(item.TrimEnd(':').Split('-')[0]), null);
                else if (indent == 4 && !item.StartsWith("- "))
                    section = item.Split(':')[0];
                else if (indent == 4 && word is not null && type is not null && section is "sense")
                    yield return (word, type, 1);
                else if (indent == 4 && word is not null && type is not null && section is "form")
                    yield return (Unquote(item[2..]), type, 1);
            }
        }
    }

    private static string Unquote(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
            return trimmed[1..^1].Replace("''", "'");
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"' ? trimmed[1..^1] : trimmed;
    }
}
