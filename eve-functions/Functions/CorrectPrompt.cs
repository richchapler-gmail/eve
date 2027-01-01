using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// Private, run by an MCP tool: correct_prompt, enrich_prompt's free spelling pass before parse_nouns and parse_locations read the prompt; the
// Transcript keeps the words as typed. decision-cheap-deterministic-work-before-a-model-call
public static class CorrectPrompt
{
    // A word typed in lower case, three letters or more, standing alone: a capital, a digit or an apostrophe beside it means a name, a code or a
    // contraction, which a dictionary of common words would wrongly change.
    private static readonly Regex LowerWord = new(@"(?<![\p{L}\p{N}'’_@/.-])[a-z]{3,}(?![\p{L}\p{N}'’_@/-]|\.\p{L})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // The common words SymSpell suggests from, Brown's and the treebank's counted words, read once per warm worker from those two tables alone,
    // so Wiktionary's millions of rows are never scanned for it.
    public static readonly string DictionaryQuery =
        "union isfuzzy=true " + maas.Data.EveTables.LexiconBrown + ", " + maas.Data.EveTables.LexiconTreebank
        + " | where Word matches regex \"^[A-Za-z]+$\" | summarize Count = sum(Count) by Word = tolower(Word) | where Count > 0";

    // Which of the words no common word matched any lexicon knows; a word Wiktionary or WordNet holds is a word, rare or not.
    public static string KnownQuery(IReadOnlyCollection<string> words)
        => $"Words | where Word in~ (dynamic([{string.Join(", ", words.Select(maas.Data.KustoText.Quote))}])) | distinct Known = tolower(Word)";

    // The most words a turn asks the person's own turns about, so a prompt of gibberish cannot build a query of hundreds of clauses.
    public const int MostOwnNames = 20;

    // A word eve has written this many times in answer to the person is a word: she spells right, so a typo of theirs, however often typed, is not
    // learned from their prompts; one she has only quoted back to them three times would be.
    public const int LearnedAnswers = 3;

    // Which of the words are the person's own and stay as typed: in their dictionary, the only ones marked Own; written with a capital in what is remembered of their
    // turns, "blu" for Blu; written in what is remembered of several of eve's answers to them; or the name of someone who uses eve, which each memory of them opens with. None without a person.
    // decision-a-persons-own-words-are-never-corrected, decision-recall-goes-through-nodes-to-chunks
    public static string? OwnNamesQuery(IReadOnlyCollection<string> words, string? userId)
    {
        var asked = words.Where(word => word.Length > 0).Take(MostOwnNames).ToList();
        if (string.IsNullOrWhiteSpace(userId) || asked.Count == 0)
            return null;
        string any = string.Join(", ", asked.Select(maas.Data.KustoText.Quote));
        var clauses = asked.Select(word =>
        {
            string capital = maas.Data.KustoText.Quote(char.ToUpperInvariant(word[0]) + word[1..]);
            string typed = maas.Data.KustoText.Quote(word);
            return $"(Said | summarize Names = countif(Chunk has_cs {capital}), Answers = dcountif(TranscriptId, Author == '{maas.Data.TranscriptLanes.EveSummaryAuthor}' and Chunk has_cs {typed}) | where Names > 0 or Answers >= {LearnedAnswers} | project Known = {typed})";
        });
        string everyWord = "dynamic([" + string.Join(", ", words.Where(word => word.Length > 0).Select(maas.Data.KustoText.Quote)) + "])";
        string dictionary = $"({maas.Data.DictionaryWordsTable.StandingQuery(userId.Trim())} and Word in ({everyWord}) | project Known = Word, Own = true)";
        string people = $"({maas.Data.EveTables.Chunks} | where Created > ago(30d) and Author == '{maas.Data.TranscriptLanes.UserSummaryAuthor}' and Chunk has_any ({everyWord}) | mv-expand Known = array_slice(split(tolower(Chunk), ' '), 0, 1) to typeof(string) | where Known in ({everyWord}) | distinct Known)";
        return string.Join("\n",
            $"let Said = materialize({maas.Data.EveTables.Chunks} | where UserId == {maas.Data.KustoText.Quote(userId.Trim())} and Chunk has_any (dynamic([{any}])) | project TranscriptId, Author, Chunk);",
            "union isfuzzy=true " + string.Join(",\n    ", clauses.Append(dictionary).Append(people)));
    }

    // The lower-case words a prompt says, each once, in the order said: the only words correct_prompt may change.
    public static IReadOnlyList<string> Candidates(string text)
        => LowerWord.Matches(text ?? string.Empty).Select(match => match.Value).Distinct(StringComparer.Ordinal).ToList();

    // Every unknown word replaced by its suggestion where it stands, case and punctuation untouched; a word with no suggestion stays as typed.
    public static string Apply(string text, IReadOnlyDictionary<string, string> fixes)
        => fixes.Count == 0 ? text : LowerWord.Replace(text, match => fixes.TryGetValue(match.Value, out var fixedWord) ? fixedWord : match.Value);

    // A short word may move one letter, a longer one two, so a typo is fixed without turning one real word into another.
    public static int MaxDistance(string word) => word.Length <= 5 ? 1 : 2;

    // Brown's and the treebank's counted words, read and built once per warm worker, by whichever prompt asks first.
    public sealed class SpellingDictionary
    {
        private readonly object _gate = new();
        private Task<SymSpell?>? _load;

        // The dictionary where it is already built, or null; asking never waits.
        public SymSpell? Ready => _load is { IsCompletedSuccessfully: true } load ? load.Result : null;

        // The load, shared by every prompt that arrives while it runs and ended by none of them, so it may outlast the answer that began it; one that failed or read no words is tried again.
        public Task<SymSpell?> LoadAsync(EnrichPrompt.QueryRows kusto)
        {
            lock (_gate)
            {
                if (_load is null || (_load.IsCompleted && Ready is null))
                    _load = Task.Run(() => ReadAsync(kusto));
                return _load;
            }
        }

        private static async Task<SymSpell?> ReadAsync(EnrichPrompt.QueryRows kusto)
        {
            var rows = await kusto(DictionaryQuery, CancellationToken.None).ConfigureAwait(false);
            if (rows.Count == 0)
                return null;
            var spelling = new SymSpell(rows.Count, 2);
            foreach (var row in rows)
            {
                string word = JsonKinds.PythonText(row["Word"]).Trim();
                if (word.Length > 0 && JsonKinds.TryReadPythonFloat(row["Count"], out double count))
                    spelling.CreateDictionaryEntry(word, Math.Max(1L, (long)count));
            }
            return spelling;
        }
    }

    private static readonly SpellingDictionary Shared = new();

    // The prompt as it is parsed, and each word changed, a doubled word taken out after the spelling pass; any failure parses the prompt as typed
    // and says why, since a turn never fails on spelling. Own is the words kept because the person's dictionary holds them.
    public static async Task<(string Corrected, IReadOnlyDictionary<string, string> Fixes, string? Error, IReadOnlyList<string> Own)> CorrectAsync(
        string text, EnrichPrompt.QueryRows kusto, CancellationToken cancellationToken, string? userId = null, SpellingDictionary? dictionary = null)
    {
        var (spelled, fixes, error, own) = await SpellAsync(text, kusto, cancellationToken, userId, dictionary ?? Shared).ConfigureAwait(false);
        var (undoubled, doubled) = RemoveDoubledWords(spelled);
        if (doubled.Count == 0)
            return (spelled, fixes, error, own);
        var all = new Dictionary<string, string>(fixes, StringComparer.Ordinal);
        foreach (var (typed, kept) in doubled)
            all[typed] = kept;
        return (undoubled, all, error, own);
    }

    // A word typed twice in a row, "It it takes", the one grammar mistake the owner's prompts showed that changes nothing else when mended.
    private static readonly Regex DoubledWord = new(@"(?<![\p{L}\p{N}'’])(\p{L}+)\s+\1(?![\p{L}\p{N}'’])", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Words English says twice on purpose, "that that" and "had had", which stay as typed.
    private static readonly HashSet<string> SaidTwiceOnPurpose = new(StringComparer.OrdinalIgnoreCase) { "that", "had", "is", "do", "very", "no", "so", "bye", "ha" };

    // The prompt with each doubled word said once, its first spelling kept, and each change as typed and as kept.
    public static (string Text, IReadOnlyDictionary<string, string> Fixes) RemoveDoubledWords(string text)
    {
        var fixes = new Dictionary<string, string>(StringComparer.Ordinal);
        string undoubled = DoubledWord.Replace(text ?? string.Empty, match =>
        {
            string word = match.Groups[1].Value;
            if (SaidTwiceOnPurpose.Contains(word))
                return match.Value;
            fixes[match.Value] = word;
            return word;
        });
        return (undoubled, fixes);
    }

    private static async Task<(string Corrected, IReadOnlyDictionary<string, string> Fixes, string? Error, IReadOnlyList<string> Own)> SpellAsync(
        string text, EnrichPrompt.QueryRows kusto, CancellationToken cancellationToken, string? userId, SpellingDictionary dictionary)
    {
        var none = new Dictionary<string, string>(StringComparer.Ordinal);
        IReadOnlyList<string> own = [];
        try
        {
            var candidates = Candidates(text);
            if (candidates.Count == 0)
                return (text, none, null, own);
            // Until the dictionary is built, the lexicons say which words are words, so a prompt spelled right never waits for it:
            // decision-a-prompt-spelled-right-never-waits-for-the-spelling-dictionary
            var ready = dictionary.Ready;
            var loading = dictionary.LoadAsync(kusto);
            var unmatched = ready is null ? candidates : candidates.Where(word => !IsCommon(ready, word)).ToList();
            if (unmatched.Count == 0)
                return (text, none, null, own);
            var known = (await kusto(KnownQuery(unmatched), cancellationToken).ConfigureAwait(false))
                .Select(row => JsonKinds.PythonText(row["Known"]).Trim()).ToHashSet(StringComparer.Ordinal);
            if (OwnNamesQuery(unmatched.Where(word => !known.Contains(word)).ToList(), userId) is { } ownNames)
            {
                var kept = await kusto(ownNames, cancellationToken).ConfigureAwait(false);
                known.UnionWith(kept.Select(row => JsonKinds.PythonText(row["Known"]).Trim()));
                own = kept.Where(row => row["Own"] is JsonValue mark && mark.TryGetValue(out bool held) && held).Select(row => JsonKinds.PythonText(row["Known"]).Trim()).ToList();
            }
            var unknown = unmatched.Where(word => !known.Contains(word)).ToList();
            if (unknown.Count == 0)
                return (text, none, null, own);

            var spelling = ready ?? await loading.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (spelling is null)
                return (text, none, "no counted words in Brown or the treebank", own);
            var fixes = Suggest(unknown, word => spelling.Lookup(word, SymSpell.Verbosity.Top, MaxDistance(word))
                .Select(item => (item.term, item.distance)).FirstOrDefault(),
                word => Split(word, spelling.WordSegmentation(word, 0).segmentedString, part => IsCommon(spelling, part)));
            return (Apply(text, fixes), fixes, null, own);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            return (text, none, error.Message, own);
        }
    }

    // Each unknown word's split into common words where it has one, else its nearest common word, kept only when it differs; lookup answers
    // the term and its distance, or none, and split answers the words it runs together, or none.
    public static Dictionary<string, string> Suggest(IEnumerable<string> unknown, Func<string, (string? Term, int Distance)> lookup,
        Func<string, string?>? split = null)
    {
        var fixes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string word in unknown)
        {
            if (split?.Invoke(word) is { Length: > 0 } words)
            {
                fixes[word] = words;
                continue;
            }
            var (term, distance) = lookup(word);
            if (!string.IsNullOrEmpty(term) && distance > 0 && !string.Equals(term, word, StringComparison.Ordinal))
                fixes[word] = term;
        }
        return fixes;
    }

    // Words typed without a space between them, "thedog" as "the dog": kept only when every letter is kept, every part is a common word of two
    // letters or more, or a or i, and no more than half are under three letters, so a typo is never split into fragments.
    public static string? Split(string word, string? segmented, Func<string, bool> isCommon)
    {
        if (word.Length < 5 || string.IsNullOrWhiteSpace(segmented))
            return null;
        var parts = segmented.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !string.Equals(string.Concat(parts), word, StringComparison.Ordinal))
            return null;
        if (parts.Count(part => part.Length < 3) * 2 > parts.Length)
            return null;
        return parts.All(part => (part.Length >= 2 || part is "a" or "i") && isCommon(part)) ? string.Join(' ', parts) : null;
    }

    private static bool IsCommon(SymSpell spelling, string word)
        => spelling.Lookup(word, SymSpell.Verbosity.Top, 0).Count > 0;

    // What the parse step's record says of the pass: the words changed, or why none could be.
    public static JsonObject Detail(string corrected, IReadOnlyDictionary<string, string> fixes, string? error)
        => new()
        {
            ["corrected"] = corrected,
            ["fixes"] = new JsonObject(fixes.Select(fix => new KeyValuePair<string, JsonNode?>(fix.Key, fix.Value))),
            ["correctError"] = error,
        };
}
