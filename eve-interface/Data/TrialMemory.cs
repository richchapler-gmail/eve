using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One remembered exchange of a trial's user: the user's words as the prompt and the assistant's as the response, as Transcripts holds them.
public sealed record TrialMemoryTurn(string TranscriptId, string Prompt, string Response)
{
    // When Eve wrote the turn down, and when its row landed in Transcripts where recall can read it; null where the row does not say.
    public DateTimeOffset? Captured { get; init; }
    public DateTimeOffset? Landed { get; init; }
}

// One piece of a trial user's graph: a node, or an edge from Source to Target by Type, and which turn and which side of it made it.
public sealed record TrialGraphPart(string TranscriptId, string Author, string Source, string Type, string Target)
{
    // When the node's or edge's row landed in Nodes or Edges, so a chain can say whether it was there when the question was asked.
    public DateTimeOffset? Landed { get; init; }

    public bool IsEdge => Type.Length > 0;
}

// What one trial remembered for one question, its own user's turns and the graph they made, so the Trials page draws only that trial's
// memory, never another user's.
public sealed record TrialMemory(IReadOnlyList<TrialMemoryTurn> Turns, IReadOnlyList<TrialGraphPart> Parts)
{
    public const string UserAuthor = "User";
    public const string EveAuthor = "Eve";

    public static readonly TrialMemory Empty = new([], []);

    // The turn of the benchmark's history this text was loaded as: a user line is a prompt, an assistant line a response; a stored prompt that opens
    // with a date line before the words, as the question is asked, still finds it. Null when no loaded turn reads the same.
    // Last finds the latest such turn, as a question asked after its history is.
    public string? TranscriptIdFor(bool isUser, string text, bool last = false)
    {
        string wanted = Normalized(text);
        if (wanted.Length == 0)
            return null;
        var turns = last ? Turns.Reverse() : Turns;
        return (turns.FirstOrDefault(turn => Normalized(isUser ? turn.Prompt : turn.Response) == wanted)
            ?? turns.FirstOrDefault(turn => Normalized(isUser ? turn.Prompt : turn.Response).EndsWith(" " + wanted, StringComparison.Ordinal)))?.TranscriptId;
    }

    // The pieces one side of one turn made, nodes first, each once.
    public IReadOnlyList<TrialGraphPart> PartsOf(string transcriptId, string author)
        => Parts.Where(part => part.TranscriptId == transcriptId && string.Equals(part.Author, author, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(part => (part.Source, part.Type, part.Target))
            .OrderBy(part => part.IsEdge)
            .ThenBy(part => part.Source, StringComparer.Ordinal)
            .ToArray();

    // "Nodes: emily, play · Edges: emily → reminded → actress", or why there is nothing to show.
    public static string Line(IReadOnlyList<TrialGraphPart> parts)
    {
        if (parts.Count == 0)
            return "This turn made no nodes or edges.";

        var nodes = parts.Where(part => !part.IsEdge).Select(part => part.Source).ToArray();
        var edges = parts.Where(part => part.IsEdge).Select(part => $"{part.Source} → {part.Type} → {part.Target}").ToArray();
        var pieces = new List<string>();
        if (nodes.Length > 0)
            pieces.Add($"Nodes ({nodes.Length}): {string.Join(", ", nodes)}");
        if (edges.Length > 0)
            pieces.Add($"Edges ({edges.Length}): {string.Join(" · ", edges)}");
        return string.Join("\n", pieces);
    }

    // The trial user's exchanges, oldest first.
    public static string TurnsQuery(string userId)
        => $"{EveTables.Transcripts} | where Role == \"Exchange\" and {TranscriptUser.Is(KustoText.Quote(userId))} | order by Timestamp asc | project TranscriptId, Prompt, Response, Captured = Timestamp, Landed = ingestion_time()";

    // Every node and edge the trial user's exchanges made, one row each: a node's Type and Target are empty.
    public static string GraphQuery(string userId)
        => $@"let turns = {EveTables.Transcripts} | where Role == ""Exchange"" and {TranscriptUser.Is(KustoText.Quote(userId))} | project TranscriptId;
union
    ({EveTables.Nodes} | where TranscriptId in (turns) | project TranscriptId, Author, Source = NodeId, Type = """", Target = """", Landed = ingestion_time()),
    ({EveTables.Edges} | where TranscriptId in (turns) | project TranscriptId, Author, Source = SourceId, Type, Target = TargetId, Landed = ingestion_time())";

    public static TrialMemory Read(IReadOnlyList<KustoRow> turns, IReadOnlyList<KustoRow> parts)
        => new(
            turns.Select(row => new TrialMemoryTurn(row.Text("TranscriptId") ?? string.Empty, row.Text("Prompt") ?? string.Empty, row.Text("Response") ?? string.Empty)
                { Captured = row.Time("Captured"), Landed = row.Time("Landed") }).ToArray(),
            parts.Select(row => new TrialGraphPart(row.Text("TranscriptId") ?? string.Empty, row.Text("Author") ?? string.Empty,
                row.Text("Source") ?? string.Empty, row.Text("Type") ?? string.Empty, row.Text("Target") ?? string.Empty) { Landed = row.Time("Landed") }).ToArray());

    private static string Normalized(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

// A benchmark turn's line split into its side and its words: "User: …" and "Prompt (the question): …" are the user's, "Assistant: …" the assistant's.
// Named Line, not Turn, because maas.Providers.ConversationTurn is the prompt-and-response pair a thread carries.
public static class ConversationLine
{
    private const string Assistant = "Assistant: ";
    private static readonly string[] UserMarks = ["User: ", "Prompt (the question): "];

    // Whether a turn's words went into the prompt Eve was given: the packed prompt holds the turn as recorded, so the turn's opening, its
    // spacing evened, is looked for in it. An empty packed prompt packed nothing.
    public static bool Packed(string? said, string? packedPrompt)
    {
        static string Even(string? text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string turn = Even(said);
        string packed = Even(packedPrompt?.Replace("\\|", "|", StringComparison.Ordinal));
        if (turn.Length == 0 || packed.Length == 0)
            return false;
        return packed.Contains(turn.Length > 80 ? turn[..80] : turn, StringComparison.Ordinal);
    }

    // A session's lines as Eve keeps them, one turn each: a user line with the assistant line after it, a user line with none when another user
    // line follows, and an assistant line alone when no user line came before it; LongMemEvalHistory.Exchanges replays them the same way.
    public static IReadOnlyList<(string? User, string? Assistant)> Pairs(IEnumerable<(bool IsUser, string Said)> lines)
    {
        var pairs = new List<(string?, string?)>();
        string? prompt = null;
        foreach (var (isUser, said) in lines ?? [])
        {
            if (isUser)
            {
                if (prompt is not null)
                    pairs.Add((prompt, null));
                prompt = said;
            }
            else
            {
                pairs.Add((prompt, said));
                prompt = null;
            }
        }
        if (prompt is not null)
            pairs.Add((prompt, null));
        return pairs;
    }

    public static (bool IsUser, string Said) Split(string? line)
    {
        string text = line ?? string.Empty;
        if (text.StartsWith(Assistant, StringComparison.Ordinal))
            return (false, text[Assistant.Length..]);
        foreach (string mark in UserMarks)
            if (text.StartsWith(mark, StringComparison.Ordinal))
                return (true, text[mark.Length..]);
        return (true, text);
    }
}

// Who said a turn, as the Conversation page labels it.
public static class ConversationSpeaker
{
    // Prompt and Response, the terms Run and recall use, with a person's name beside where the benchmark names them, as LoCoMo does;
    // a turn is named for what it is, not for how a benchmark casts it.
    public static string Label(bool isUser, string? name)
    {
        string speaker = isUser ? TranscriptLanes.Prompt : TranscriptLanes.Response;
        return name is { Length: > 0 } ? $"{speaker} ({name})" : speaker;
    }
}

// Where a word occurs in a question's history and in a trial's graph, so an answer that says it has no memory of something can be checked against where it was said.
public static class HistorySearch
{
    // Whether a turn's text holds the word, case aside; an empty word matches nothing.
    public static bool Holds(string? text, string? word)
        => !string.IsNullOrWhiteSpace(word) && (text ?? string.Empty).Contains(word.Trim(), StringComparison.OrdinalIgnoreCase);

    // A text cut at each place the word occurs, case aside, so a page can mark the word alone; no word is the whole text, unmarked.
    public static IReadOnlyList<(string Piece, bool Match)> Pieces(string? text, string? word)
    {
        string whole = text ?? string.Empty;
        string sought = (word ?? string.Empty).Trim();
        var pieces = new List<(string, bool)>();
        int at = 0;
        while (sought.Length > 0 && at < whole.Length)
        {
            int found = whole.IndexOf(sought, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                break;
            if (found > at)
                pieces.Add((whole[at..found], false));
            pieces.Add((whole.Substring(found, sought.Length), true));
            at = found + sought.Length;
        }
        if (at < whole.Length || pieces.Count == 0)
            pieces.Add((whole[at..], false));
        return pieces;
    }

    // "3 turns hold "gamepad"", beside the search.
    public static string MatchesLine(int matches, string word)
        => string.Create(CultureInfo.InvariantCulture, $"{matches} {(matches == 1 ? "turn holds" : "turns hold")} \"{word}\"");

    // How many of a question's history turns hold the word in their text, the count shown beside the filter.
    public static int Matching(EvaluationBox question, string? word)
        => (question?.Children ?? []).SelectMany(session => session.Children).SelectMany(conversation => conversation.Children).Count(turn => Holds(turn.Detail, word));

    // Whether a session holds the word in any of its turns' text, so a filtered history shows only the sessions worth reading.
    public static bool InSession(EvaluationBox session, string? word)
        => (session?.Children ?? []).SelectMany(conversation => conversation.Children).Any(turn => Holds(turn.Detail, word));

    // Whether a turn's own graph pieces hold the word as a node's name, an edge's verb or one of its ends, so a turn that made a node stands out though its words differ.
    public static bool Made(IEnumerable<TrialGraphPart> parts, string? word)
        => !string.IsNullOrWhiteSpace(word) && (parts ?? []).Any(part =>
            new[] { part.Source, part.Type, part.Target }.Any(name => string.Equals(name, word.Trim(), StringComparison.OrdinalIgnoreCase)));
}

// Where a turn's small graph puts each node and edge: the nodes evenly round an ellipse inside the box, every edge's ends among them, so the sketch is the same each time it is drawn.
public sealed record SketchNode(string Name, double X, double Y);
public sealed record SketchEdge(SketchNode From, string Type, SketchNode To);
public sealed record SketchLayout(IReadOnlyList<SketchNode> Nodes, IReadOnlyList<SketchEdge> Edges);

public static class GraphSketch
{
    // The graph's node and verb names an expanded line lights: each piece its own turn made, and each name its words hold, so an Assistant line
    // whose turn made no node still lights the nodes it speaks of.
    public static IReadOnlySet<string> NamesIn(IEnumerable<TrialGraphPart> parts, IEnumerable<(string Said, IReadOnlyList<TrialGraphPart> Parts)> opened)
    {
        var names = (parts ?? []).SelectMany(part => part.IsEdge ? new[] { part.Source, part.Type, part.Target } : new[] { part.Source })
            .Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lit = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (said, own) in opened ?? [])
        {
            foreach (var part in own)
                foreach (string name in part.IsEdge ? new[] { part.Source, part.Type, part.Target } : new[] { part.Source })
                    if (names.Contains(name))
                        lit.Add(name);
            foreach (string name in names)
                if (System.Text.RegularExpressions.Regex.IsMatch(said ?? string.Empty, $@"\b{System.Text.RegularExpressions.Regex.Escape(name)}\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    lit.Add(name);
        }
        return lit;
    }

    // The ring is inset from the box by a margin, wider on the right where the labels run.
    public static SketchLayout Layout(IReadOnlyList<TrialGraphPart> parts, double width, double height)
    {
        var names = (parts ?? [])
            .SelectMany(part => part.IsEdge ? new[] { part.Source, part.Target } : new[] { part.Source })
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        double centreX = width * 0.42, centreY = height / 2, radiusX = width * 0.32, radiusY = height / 2 - 12;
        var nodes = names.Select((name, index) =>
        {
            double angle = names.Length == 1 ? 0 : 2 * Math.PI * index / names.Length - Math.PI / 2;
            return new SketchNode(name, names.Length == 1 ? centreX : centreX + radiusX * Math.Cos(angle), names.Length == 1 ? centreY : centreY + radiusY * Math.Sin(angle));
        }).ToArray();
        var byName = nodes.ToDictionary(node => node.Name, StringComparer.Ordinal);
        var edges = (parts ?? []).Where(part => part.IsEdge && byName.ContainsKey(part.Source) && byName.ContainsKey(part.Target))
            .Select(part => new SketchEdge(byName[part.Source], part.Type, byName[part.Target]))
            .ToArray();
        return new SketchLayout(nodes, edges);
    }
}
