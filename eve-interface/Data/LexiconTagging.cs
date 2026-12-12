using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// What decided a word's parts, as fnParse's TaggedBy column names it: the lexicons, the stop list, or none, since a word no lexicon holds
// has no parts; NotGiven is an fnParse deployed before it gave every part.
public enum TagSource { Lexicon, None, Excluded, NotGiven }

// One row of a tagged sentence on Words: the word, what the graph makes of it, how its tag was reached, and the parts that made it a node
// or an edge, which enrich_prompt's Parse box highlights in each lexicon's column.
public sealed record LexiconWordRow(string Word, string Role, string Why, bool Used, IReadOnlyList<string>? Parts = null);

// What the lexicons hold, and a sentence tagged by the deployed fnParse, each word with the reason fnParse gives, then the compounds and
// triples fnFindCompounds and fnFindTriples read from the same tags.
public static class LexiconTagging
{
    public static string Query(string text) => $"fnParse({KustoText.Quote(text ?? string.Empty)})";

    // Each lexicon's rows by tag, under its key, read through Lexicon, which holds none of a lexicon not loaded.
    public static readonly string CountsQuery = $"{EveTables.Lexicon} | summarize Rows = count() by Tag, List = Source";

    // An fnParse deployed before it gave every part names a lexicon or nothing, which is said as such rather than guessed.
    public static TagSource ReadTaggedBy(string? taggedBy) => taggedBy switch
    {
        "lexicon" => TagSource.Lexicon,
        "none" => TagSource.None,
        "excluded" => TagSource.Excluded,
        _ => TagSource.NotGiven
    };

    public static IReadOnlyList<ParsedWord> Read(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => new ParsedWord(row.Int("Sentence"), row.Int("Position"), row.Text("Word") ?? string.Empty,
                Tags(row), ReadTaggedBy(row.Text("TaggedBy"))))
            .OrderBy(word => word.Position).ToArray();

    // An fnParse deployed before Tags gives one Tag, read as a list of one so the page still draws until Deploy All.
    private static IReadOnlyList<string> Tags(KustoRow row)
        => row.Strings("Tags") is { Count: > 0 } tags ? tags : row.Text("Tag") is { Length: > 0 } tag ? [tag] : [];

    // A run of adjacent nouns as fnFindCompounds returns it, as one line.
    public static IReadOnlyList<string> ReadCompounds(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).OrderBy(row => row.Int("Position")).Select(row => row.Text("Compound") ?? string.Empty).Where(text => text.Length > 0).ToArray();

    // A verb with the nouns either side as fnFindTriples returns it, as "source → verb → target".
    public static IReadOnlyList<string> ReadTriples(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).OrderBy(row => row.Int("Position"))
            .Select(row => $"{row.Text("Source")} → {row.Text("Verb")} → {row.Text("Target")}").ToArray();

    public static string FoundLine(string noun, IReadOnlyList<string> found)
        => found.Count == 0 ? $"No {noun}." : string.Join(" · ", found);

    // Every word in the order said, so a word the graph leaves out is shown with why rather than missing.
    public static IReadOnlyList<LexiconWordRow> Rows(IReadOnlyList<ParsedWord> words)
    {
        var all = (words ?? []).ToArray();
        var verbs = QuestionWords.Verbs(all);
        var verbWords = all.Where(word => word.IsVerb).ToArray();
        var verbOf = verbWords.Zip(verbs).ToDictionary(pair => pair.First.Position, pair => pair.Second);

        return all.Select(word =>
        {
            string why = $"{QuestionWords.TagNames(word.Tags)}, {QuestionWords.TaggedBy(word)}";

            VerbBadge? verb = verbOf.GetValueOrDefault(word.Position);
            // A word the lexicons call a noun and a verb is a node, and an edge too when it sits between two other nouns.
            var nounParts = word.Tags.Where(QuestionWords.NounTags.Contains).ToArray();
            var verbParts = word.Tags.Where(QuestionWords.VerbTags.Contains).ToArray();
            if (word.IsNoun)
                return verb is { Kept: true }
                    ? new LexiconWordRow(word.Word, $"a node, and an edge, {verb.Source} to {verb.Target}", why, true, [.. nounParts, .. verbParts])
                    : new LexiconWordRow(word.Word, "a node", why, true, nounParts);
            if (verb is not null)
                return verb.Kept
                    ? new LexiconWordRow(word.Word, $"an edge, {verb.Source} to {verb.Target}", why, true, verbParts)
                    : new LexiconWordRow(word.Word, $"no edge: {verb.Why}", why, false);
            return new LexiconWordRow(word.Word, "not used", why, false);
        }).ToArray();
    }

    // The rows each list holds by tag, as Data Explorer returned them; a list it holds nothing of is absent.
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> ReadCounts(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).GroupBy(row => row.Text("List") ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => (IReadOnlyDictionary<string, long>)group.ToDictionary(row => row.Text("Tag") ?? string.Empty, row => (long)row.Int("Rows"), StringComparer.Ordinal),
                StringComparer.Ordinal);

    // Where a list stands against Data Explorer, by its rows per tag: one answer both a list's line and its lexicon's Import line read.
    public enum ListStanding { NotRead, NotImported, Imported, Differs }

    public static ListStanding Standing(IReadOnlyList<PosTagEntry> embedded, IReadOnlyDictionary<string, long>? deployed)
    {
        if (deployed is null)
            return ListStanding.NotRead;
        if (deployed.Count == 0)
            return ListStanding.NotImported;
        // A list not on this machine, Wiktionary's before a Download, has nothing to compare against, so what Data Explorer holds stands.
        if (embedded.Count == 0)
            return ListStanding.Imported;
        var byTag = ByTag(embedded);
        return byTag.Count == deployed.Count && byTag.All(pair => deployed.TryGetValue(pair.Key, out long rows) && rows == pair.Value)
            ? ListStanding.Imported
            : ListStanding.Differs;
    }

    // Counted once per list, since Lexicons redraws after every step and Wiktionary's list holds over a million rows.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<PosTagEntry>, Dictionary<string, long>> TagCounts = new();

    private static Dictionary<string, long> ByTag(IReadOnlyList<PosTagEntry>? embedded)
        => TagCounts.GetValue(embedded ?? [], list => list.GroupBy(entry => entry.Tag, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (long)group.Count(), StringComparer.Ordinal));
}

// One word as the Words page shows it: every part fnParse gives it, every part each lexicon gives it, comma joined, or none, and for a tagged
// sentence what the graph makes of it and why.
public sealed record WordSources(string Word, string Tag, string Treebank, string WordNet, string Wiktionary, string Brown,
    string Role = "", string Why = "", bool Used = true)
{
    // How many of the four hold it, the column Words sorts by to find what every lexicon agrees on or only one holds.
    public int Lexicons => new[] { Treebank, WordNet, Wiktionary, Brown }.Count(tags => tags.Length > 0);

    // Every part any of the four gives it.
    public IReadOnlyList<string> AllTags => new[] { Treebank, WordNet, Wiktionary, Brown }.SelectMany(Split).Distinct(StringComparer.Ordinal).ToArray();

    // A noun to one of the four and grammar to none, so a possible node.
    public bool IsNoun => QuestionWords.IsNoun(AllTags);

    public static IReadOnlyList<string> Split(string tags) => tags.Split(',', StringSplitOptions.RemoveEmptyEntries);
}

// The types Words filters by, each a name on screen over the tags it covers, chosen several at a time; a word shows when a chosen lexicon
// gives it a chosen type.
public static class WordTypes
{
    public static readonly IReadOnlyList<(string Value, string Label)> All =
    [
        ("NOUN", "noun"), ("PROPN", "name"), ("VERB", "verb"), ("AUX", "helper verb"), ("ADJ", "adjective"), ("ADV", "adverb"),
        ("PRON", "pronoun"), ("DET", "determiner"), ("ADP", "preposition"), ("CCONJ,SCONJ", "conjunction"), ("PART", "particle"),
        ("NUM", "number"), ("INTJ", "interjection"), ("X,SYM", "other")
    ];

    // The tags the chosen parts cover; every part chosen is no filter at all.
    public static IReadOnlyList<string> Tags(IReadOnlyCollection<string> chosen)
        => chosen.Count >= All.Count ? [] : chosen.SelectMany(value => value.Split(',')).Distinct(StringComparer.Ordinal).ToArray();

    // A verb's turns are the edges it names; only a choice of verbs alone counts edges, any other counts nodes.
    public static bool CountsEdges(IReadOnlyList<string> tags) => tags.Count > 0 && tags.All(tag => QuestionWords.VerbTags.Contains(tag));

    // What else the lexicons call a word, past the parts chosen, so a noun that some call a verb says "also a verb".
    public static string Also(IReadOnlyList<string> tags, WordSources word)
    {
        if (tags.Count == 0)
            return string.Empty;
        var others = word.AllTags.Where(tag => !tags.Contains(tag)).Select(QuestionWords.TagName).Distinct(StringComparer.Ordinal).ToArray();
        return others.Length == 0 ? string.Empty : "also " + string.Join(", ", others.Select(name => (name.Length > 0 && "aeiou".Contains(name[0]) ? "an " : "a ") + name));
    }
}

// A heading of the Words table that sorts it.
public enum WordsColumn { Word, Tag, Lexicons }

// The Words page: every word the four lexicons hold, a column each, searched and paged in Data Explorer, or a sentence tagged by fnParse
// with each word looked up in all four, so each column shows what that lexicon gives the word beside every part fnParse reads.
public static class LexiconWords
{
    public const int PageSize = 50;

    private static readonly string Sources = $"{EveTables.Lexicon} | project Entry = Word, Tag, Count, Source";

    // Each lexicon's cell holds every part it gives the word, comma joined; Tag is every UD part any of the four gives it, as fnParse reads it.
    private static readonly string ByEntry =
        "| summarize Count = sum(Count) by Entry, Source, Tag\n" +
        "| as rows | summarize Treebank = strcat_array(array_sort_asc(make_set_if(Tag, Source == \"Treebank\")), \",\"), " +
        "WordNet = strcat_array(array_sort_asc(make_set_if(Tag, Source == \"WordNet\")), \",\"), " +
        "Wiktionary = strcat_array(array_sort_asc(make_set_if(Tag, Source == \"Wiktionary\")), \",\"), " +
        "Brown = strcat_array(array_sort_asc(make_set_if(Tag, Source == \"Brown\")), \",\") by Entry\n" +
        $"| lookup kind=leftouter (rows | where Tag in ({UdTags}) | summarize Parts = strcat_array(array_sort_asc(make_set(Tag)), \",\") by Entry) on Entry\n" +
        "| extend Tag = coalesce(Parts, \"\") | project-away Parts\n" +
        "| extend Lexicons = toint(isnotempty(Treebank)) + toint(isnotempty(WordNet)) + toint(isnotempty(Wiktionary)) + toint(isnotempty(Brown))";

    // Universal Dependencies' seventeen parts, the ones fnParse reads; a lexicon keeps any other under its source's own name.
    public const string UdTags = "\"NOUN\", \"PROPN\", \"VERB\", \"AUX\", \"ADJ\", \"ADV\", \"PRON\", \"DET\", \"ADP\", \"CCONJ\", \"SCONJ\", \"PART\", \"NUM\", \"INTJ\", \"SYM\", \"PUNCT\", \"X\"";

    // Sorted and paged in Data Explorer, so a heading pressed orders every match and each page is the next of the same order.
    // A word is in the graph when Nodes holds it, lowercased as Nodes keeps it, from any turn.
    public static string Query(string? search, WordsColumn column = WordsColumn.Word, bool descending = false, int page = 0,
        IReadOnlyList<string>? tags = null, IReadOnlyList<string>? lexicons = null)
    {
        tags ??= [];
        string filter = string.IsNullOrWhiteSpace(search) ? string.Empty : $"\n| where Entry contains {KustoText.Quote(search.Trim())}";
        string direction = descending ? "desc" : "asc";
        string order = column switch
        {
            WordsColumn.Tag => $"Tag {direction}, Letters desc, Entry asc",
            WordsColumn.Lexicons => $"Lexicons {direction}, Letters desc, Entry asc",
            _ => $"Letters desc, Entry {direction}"
        };
        int skip = Math.Max(page, 0) * PageSize;
        // A verb's turns are the edges it names, a noun's the nodes it is; Edges keeps its verb in Type.
        string graphed = (WordTypes.CountsEdges(tags)
                ? $"\n| extend NodeId = tolower(Entry) | lookup kind=leftouter ({EveTables.Edges} | summarize Turns = dcount(TranscriptId) by NodeId = Type) on NodeId"
                : $"\n| extend NodeId = tolower(Entry) | lookup kind=leftouter ({EveTables.Nodes} | summarize Turns = dcount(TranscriptId) by NodeId) on NodeId") +
            "\n| extend Turns = coalesce(Turns, 0)" + PartFilter(tags, lexicons ?? []);
        // Materialized, so the page and its total read one summary of every word rather than two; on a small cluster two ran out of memory.
        // The answer is kept a day in Data Explorer's results cache, since the lexicons change only when one is imported, so a page asked again is
        // not summarized again.
        return $"{CachedADay}let entries = materialize({Sources}{filter}\n{ByEntry}{graphed});\n" +
               // Words that begin with a letter come before punctuation and digits, so a page opens on words and not on runs of "!".
               "entries | extend Letters = Entry matches regex \"^[[:alpha:]]\" " +
               $"| order by {order} | serialize Row = row_number() | where Row > {skip} and Row <= {skip + PageSize}\n" +
               "| extend Total = toscalar(entries | count)";
    }

    // A word a chosen lexicon holds, given a chosen part by one of them; no clause when every part and every lexicon is chosen, or none is.
    public static string PartFilter(IReadOnlyList<string> tags, IReadOnlyList<string> lexicons)
    {
        var columns = lexicons.Count == 0 ? LexiconSources.Keys : LexiconSources.Keys.Where(lexicons.Contains).ToArray();
        if (tags.Count == 0 && columns.Count == LexiconSources.Keys.Count)
            return string.Empty;
        if (tags.Count == 0)
            return $"\n| where {string.Join(" or ", columns.Select(column => $"isnotempty({column})"))}";
        string set = "dynamic([" + string.Join(", ", tags.Select(tag => "\"" + tag + "\"")) + "])";
        return $"\n| where {string.Join(" or ", columns.Select(column => $"array_length(set_intersect(split({column}, \",\"), {set})) > 0"))}";
    }

    // Each word of a sentence as written, in the order said, looked up lowercased in all four; the tokens are fnParse's, one to a position.
    public static string SentenceQuery(string text)
        => $"let text = {KustoText.Quote(text ?? string.Empty)};\n" +
           $"let entries = {Sources}\n{ByEntry};\n" +
           "print Words = extract_all(@\"([A-Za-z]+(?:n['’]t)?)\", text) | mv-expand with_itemindex=Position Entry = Words\n" +
           "| project Position = toint(Position), Entry = tostring(Entry), Lowered = tolower(tostring(Entry))\n" +
           "| join kind=leftouter (entries | project Lowered = Entry, Treebank, WordNet, Wiktionary, Brown) on Lowered\n" +
           "| project Position, Entry, Treebank, WordNet, Wiktionary, Brown | order by Position asc";

    public const string GetFunctionName = "get_words";

    private const string CachedADay = "set query_results_cache_max_age = time(1d);\n";

    // Each lexicon's rows by part, for the Sources chart above the words, kept a day as the words are.
    public static readonly string SourcesQuery = CachedADay + LexiconTagging.CountsQuery;

    // Each lexicon's rows by part as Words names a part, a tag no part names counted as other, the lexicons in their own order.
    public static System.Text.Json.Nodes.JsonArray SourceCounts(IReadOnlyList<KustoRow> rows)
    {
        string Label(string tag) => WordTypes.All.FirstOrDefault(type => type.Value.Split(',').Contains(tag)).Label ?? "other";
        var counts = LexiconTagging.ReadCounts(rows);
        return new System.Text.Json.Nodes.JsonArray(LexiconSources.Keys.Where(counts.ContainsKey).Select(key => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
        {
            ["source"] = key,
            ["parts"] = new System.Text.Json.Nodes.JsonObject(counts[key].GroupBy(pair => Label(pair.Key)).OrderByDescending(group => group.Sum(pair => pair.Value))
                .Select(group => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(group.Key, group.Sum(pair => pair.Value)))),
        }).ToArray());
    }

    // Only the parts Words offers, since a part is written into the query as it is given.
    public static IReadOnlyList<string> ChosenTags(System.Text.Json.Nodes.JsonObject body)
        => WordTypes.Tags((body["parts"] as System.Text.Json.Nodes.JsonArray ?? [])
            .Select(item => item is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? text) ? text : null)
            .OfType<string>().Where(part => WordTypes.All.Any(type => type.Value == part)).ToHashSet(StringComparer.Ordinal));

    // get_words' query from its arguments: the words searched, the column sorted by, the page, and the parts and lexicons chosen.
    public static (string Query, bool Edges, int Page) Ask(System.Text.Json.Nodes.JsonObject body)
    {
        string? Text(string name) => body[name] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? text) ? text : null;
        IReadOnlyList<string> List(string name) => (body[name] as System.Text.Json.Nodes.JsonArray ?? [])
            .Select(item => item is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? text) ? text : null)
            .OfType<string>().Where(text => text.Length > 0).ToArray();
        var column = Enum.TryParse(Text("sort"), ignoreCase: true, out WordsColumn sorted) ? sorted : WordsColumn.Word;
        bool descending = body["descending"] is System.Text.Json.Nodes.JsonValue flag && flag.TryGetValue(out bool down) && down;
        int page = body["page"] is System.Text.Json.Nodes.JsonValue number && number.TryGetValue(out int given) ? Math.Max(given, 0) : 0;
        var tags = ChosenTags(body);
        var lexicons = List("lexicons").Where(LexiconSources.Keys.Contains).ToArray();
        return (Query(Text("search"), column, descending, page, tags, lexicons), WordTypes.CountsEdges(tags), page);
    }

    // get_words' answer: a page of words, what each lexicon gives each, whether a turn made it part of the graph, and the total matched.
    // Each word also as the desktop's row showed it: its parts by name, each lexicon's parts by name or ✗, "3 of 4", what else the lexicons call it
    // past the parts chosen, why, and whether the graph uses it.
    public static System.Text.Json.Nodes.JsonObject Answer(IReadOnlyList<KustoRow> rows, bool edges, int page, IReadOnlyList<string>? chosenTags = null)
    {
        var (words, total) = Read(rows, edges);
        static string Cell(string tags) => tags.Length > 0 ? string.Join(", ", WordSources.Split(tags).Select(QuestionWords.TagName).Distinct(StringComparer.Ordinal)) : "✗";
        return new System.Text.Json.Nodes.JsonObject
        {
            ["words"] = new System.Text.Json.Nodes.JsonArray(words.Select(word => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            {
                ["word"] = word.Word, ["parts"] = word.Tag, ["treebank"] = word.Treebank, ["wordNet"] = word.WordNet,
                ["wiktionary"] = word.Wiktionary, ["brown"] = word.Brown, ["lexicons"] = word.Lexicons, ["inGraph"] = word.Role,
                ["tagName"] = QuestionWords.TagNames(WordSources.Split(word.Tag)),
                ["role"] = string.Join(" · ", new[] { word.Role, WordTypes.Also(chosenTags ?? [], word) }.Where(part => part.Length > 0)),
                ["why"] = word.Why.Length > 0 ? word.Why : $"{QuestionWords.TagNames(WordSources.Split(word.Tag))}, every part the lexicons give it",
                ["used"] = word.Used, ["appearsIn"] = $"{word.Lexicons} of 4",
                ["treebankNames"] = Cell(word.Treebank), ["wordNetNames"] = Cell(word.WordNet), ["wiktionaryNames"] = Cell(word.Wiktionary), ["brownNames"] = Cell(word.Brown),
            }).ToArray()),
            ["total"] = total,
            ["page"] = page,
            ["pages"] = Pages(total),
        };
    }

    // A heading pressed sorts by it, and pressed again reverses it; another heading starts ascending.
    public static (WordsColumn Column, bool Descending) Press(WordsColumn current, bool descending, WordsColumn pressed)
        => pressed == current ? (current, !descending) : (pressed, false);

    private static WordSources Row(KustoRow row, string tag)
        => new(row.Text("Entry") ?? string.Empty, tag, row.Text("Treebank") ?? string.Empty, row.Text("WordNet") ?? string.Empty,
            row.Text("Wiktionary") ?? string.Empty, row.Text("Brown") ?? string.Empty);

    // A searched word says how many turns made it a node, where a tagged sentence's says what this sentence would make of it.
    public static (IReadOnlyList<WordSources> Words, int Total) Read(IReadOnlyList<KustoRow> rows, bool edges = false)
    {
        var all = rows ?? [];
        return (all.Select(row => Row(row, row.Text("Tag") ?? string.Empty) with { Role = InGraph(row.Int("Turns"), edges) }).ToArray(), all.Count == 0 ? 0 : all[0].Int("Total"));
    }

    public static string InGraph(int turns, bool edges = false)
    {
        string what = edges ? "an edge" : "a node";
        return turns switch
        {
            <= 0 => string.Empty,
            1 => $"{what} in 1 turn",
            _ => $"{what} in {turns.ToString("N0", CultureInfo.InvariantCulture)} turns"
        };
    }

    // A sentence's words with fnParse's parts, role and reason beside each lexicon's own; both lists are in the order said, a word to a position.
    public static IReadOnlyList<WordSources> ReadSentence(IReadOnlyList<KustoRow> rows, IReadOnlyList<ParsedWord> parsed, IReadOnlyList<LexiconWordRow> graphed)
        => (rows ?? []).Select((row, index) =>
        {
            var word = Row(row, index < parsed.Count ? string.Join(",", parsed[index].Tags) : string.Empty);
            return index < graphed.Count ? word with { Role = graphed[index].Role, Why = graphed[index].Why, Used = graphed[index].Used } : word;
        }).ToArray();

    // "1–50 of 1,234 words holding "to"", with Previous and Next for the rest.
    public static string Line(int page, int shown, int total, string? search)
    {
        string matched = string.IsNullOrWhiteSpace(search) ? "words" : $"words holding \"{search.Trim()}\"";
        if (total == 0)
            return $"No {matched}.";
        int first = page * PageSize + 1;
        return $"{first.ToString("N0", CultureInfo.InvariantCulture)}–{(first + shown - 1).ToString("N0", CultureInfo.InvariantCulture)} of {total.ToString("N0", CultureInfo.InvariantCulture)} {matched}.";
    }

    public static int Pages(int total) => Math.Max(1, (total + PageSize - 1) / PageSize);
}

// One lexicon as Lexicons draws it, the way Benchmarks draws a benchmark: its name, paper, facts, rows on this machine and table.
public sealed record LexiconSource(string Key, string Name, string Reference, string Facts, IReadOnlyList<PosTagEntry> Rows, string Table);

// Each lexicon's paper and where its files come from, in the few words a box's heading has room for, as BenchmarkSources does.
public static class LexiconSources
{
    public const string Treebank = "Treebank";
    public const string WordNet = "WordNet";
    public const string Wiktionary = "Wiktionary";
    public const string Brown = "Brown";

    // The treebank's and WordNet's lists ship in the build; Wiktionary's is too large and Brown's license is noncommercial, so each is on this
    // machine only after a Download.
    public static bool IsBuiltIn(string key) => key is not (Wiktionary or Brown);
    public const string WiktionaryName = "English Wiktionary, by Wiktextract";
    public const string WiktionaryLicense = "CC BY-SA 4.0 and GFDL, as Wiktionary's text";
    public const string WiktionaryReference = "Ylonen, 2022, LREC · files from kaikki.org";
    public const string BrownName = "Brown Corpus, Form C, tagged";
    public const string BrownLicense = "Noncommercial use, redistribution permitted, as NLTK's copy states";
    public const string BrownReference = "Francis & Kučera, 1964 · files from NLTK on GitHub";
    public const string TreebankReference = "Silveira et al., 2014, LREC · files from GitHub";
    public const string WordNetReference = "McCrae et al., 2019, GWC · files from GitHub";

    // The four by key, in the order Lexicons draws them; Words names its columns the same.
    public static readonly IReadOnlyList<string> Keys = [Treebank, WordNet, Wiktionary, Brown];

    // In the order Lexicons draws them.
    public static IReadOnlyList<LexiconSource> All(WordListData treebank, WordListData wordNet, WordListData? wiktionary = null, WordListData? brown = null) =>
    [
        new(Treebank, treebank.Source, TreebankReference, $"{treebank.Tagset} · {treebank.License} · {treebank.SourceUrl}", treebank.Words, EveTables.LexiconTreebank),
        new(WordNet, wordNet.Source, WordNetReference, $"{wordNet.Tagset} · {wordNet.License} · {wordNet.SourceUrl}", wordNet.Words, EveTables.LexiconWordNet),
        new(Wiktionary, WiktionaryName, WiktionaryReference, $"Universal Dependencies UPOS · {WiktionaryLicense} · https://kaikki.org/dictionary/rawdata.html", wiktionary?.Words ?? [], EveTables.LexiconWiktionary),
        new(Brown, BrownName, BrownReference, $"Universal Dependencies UPOS · {BrownLicense} · https://github.com/nltk/nltk_data", brown?.Words ?? [], EveTables.LexiconBrown)
    ];

    // What a purge takes and what fnParse does without it, said before it runs; the treebank is the list fnParse leans on, so its warning is plain.
    public static string PurgeWarning(string key) => key switch
    {
        WordNet => "WordNet's words go from Azure Data Explorer. fnParse gives each word only the parts the other three hold until eve loads WordNet again over MCP.",
        Brown => "Brown's words go from Azure Data Explorer. fnParse gives each word only the parts the other three hold until eve loads Brown again over MCP.",
        Wiktionary => "Wiktionary's words go from Azure Data Explorer. fnParse gives each word only the parts the other three hold until eve loads Wiktionary again over MCP; its files stay in eve's storage, so it is not fetched again unless its source changed.",
        _ => "The treebank's words go from Azure Data Explorer. Until eve loads it again over MCP, fnParse gives each word only the parts WordNet, Wiktionary and Brown hold, so a word loses any part only the treebank gives it, and turns graphed meanwhile can lose verbs."
    };

    public static IReadOnlyList<string> PurgeCommands(LexiconSource source) => [$".clear table {source.Table} data"];

    // The name a table's Source column shows, short enough for one cell; several sources are joined with " · ". A lexicon's plain name on
    // the screen, in words and without its version.
    public static string ShortName(string source)
        => source.StartsWith("Universal Dependencies English Web Treebank ", StringComparison.Ordinal)
            ? LexiconSources.Treebank
            : source.StartsWith("Open English WordNet ", StringComparison.Ordinal)
                ? LexiconSources.WordNet
                : source;
}

// A running Download or Import's log line cut to what fits under its button.
public static class LexiconProgress
{
    // Anywhere in the line, since FetchFile goes on past the size with its share and time, "248.0 of 2939.7 MB, 8%, elapsed 2:00s".
    private static readonly System.Text.RegularExpressions.Regex Megabytes = new(@"([\d,.]+ (?:of [\d,.]+ )?MB)");
    private static readonly System.Text.RegularExpressions.Regex Batch = new(@"batch (\d+)/(\d+)$");
    private static readonly System.Text.RegularExpressions.Regex Rows = new(@"holds (\S+) of (\d+) rows");

    public static string Short(string line)
    {
        string text = (line ?? string.Empty).Trim();
        string verb = text.Split(' ', ':')[0].ToLowerInvariant();
        if (Megabytes.Match(text) is { Success: true } megabytes)
            return verb == "converting" ? $"converting {megabytes.Groups[1].Value}" : megabytes.Groups[1].Value;
        if (Batch.Match(text) is { Success: true } batch)
            return $"batch {batch.Groups[1].Value} of {batch.Groups[2].Value}";
        if (Rows.Match(text) is { Success: true } rows)
            return $"{rows.Groups[1].Value} of {rows.Groups[2].Value} rows";
        return verb.Length > 0 ? verb : "working";
    }
}

// The names of the Data Explorer functions that read compounds and triples from fnParse, here so the desktop's readers and DataExplorerTables,
// which declares them, name them once.
public static class GraphFunctions
{
    public const string FindCompounds = "fnFindCompounds";
    public const string FindTriples = "fnFindTriples";
}
