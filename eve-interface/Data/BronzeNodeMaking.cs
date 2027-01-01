using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Bronze nodes and the joins between them as the Bronze Node prompt names them: its reply read into rows, and the rule that finds the memories a node stands on.
// decision-bronze-nodes-stand-beside-the-dictionaries-rows
public static class BronzeNodeMaking
{
    public const string Caller = "name-things";

    // The Position of the one row a side leaves when nothing was found in it, or it would look unread.
    public const int NothingFound = -1;

    // What stands before a verb that was denied.
    public const string NotWord = "not ";

    private const string NodeWord = "node", EdgeWord = "edge";
    private const int ShortestWord = 4;
    private const int LongestShown = 200;

    // How a line may open: the ways a thing is said.
    private static readonly IReadOnlyList<string> Kinds = [ChunkKinds.Fact, ChunkKinds.Opinion, ChunkKinds.Preference, ChunkKinds.Plan, ChunkKinds.Question, ChunkKinds.Joke];

    // The words a reply is read by, which the prompt must go on asking for.
    public static IReadOnlyList<string> ReadBy { get; } = [NodeWord, EdgeWord, .. Kinds, TurnSummary.NoFacts];

    // The rows as their tables keep them; the names are the columns.
    public sealed record NodeRow(string UserId, string TranscriptId, string Author, int Position, string NodeId, string Words, string TypeId, string Model, DateTime Created, long Write);

    public sealed record EdgeRow(string UserId, string TranscriptId, string Author, int Position, string SourceId, string Type, string TargetId, string Kind, bool Denied, string Model, DateTime Created, long Write);

    public sealed record Node(int Position, string NodeId, string Words, string TypeId);

    public sealed record Edge(int Position, string SourceId, string Type, string TargetId, string Kind, bool Denied);

    // One side of a turn as its replies were read: each thing once, the joins whose two ends are among them, and for each reply what was made of it and what was left out, with why.
    public sealed record Reading(IReadOnlyList<Node> Nodes, IReadOnlyList<Edge> Edges, IReadOnlyList<IReadOnlyList<PromptSteps.Word>> Replies)
    {
        public int JoinsDropped { get; init; }
    }

    // Null when a reply holds no line that can be read and doesn't say there is nothing, so a side is never kept half read.
    public static Reading? Read(IReadOnlyList<string> replies, KnownNodeTypes types)
    {
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        var words = replies.Select(_ => new List<PromptSteps.Word>()).ToList();
        var joins = new List<(int Reply, int Position, string Kind, string[] Parts)>();
        int position = 0;
        foreach (var (reply, at) in replies.Select((reply, at) => (reply, at)))
        {
            bool read = false;
            foreach (string line in reply.Split('\n').Select(line => line.Trim().TrimStart('-', '*').Trim()).Where(line => line.Length > 0))
            {
                if (string.Equals(line.TrimEnd('.'), TurnSummary.NoFacts, StringComparison.OrdinalIgnoreCase))
                {
                    read = true;
                    continue;
                }
                position++;
                var (kind, parts) = Parted(line);
                if (parts is [NodeWord, { Length: > 0 } name, ..] && parts.Length <= 3)
                {
                    var node = new Node(position, name.ToLowerInvariant(), name, types.IdOf(parts.ElementAtOrDefault(2) ?? string.Empty, NodeTiers.BronzeNodeTier));
                    if (nodes.TryAdd(node.NodeId, node))
                        words[at].Add(new(node.Words, PromptSteps.Added, string.Empty, node.TypeId, []));
                }
                else if (parts is [EdgeWord, { Length: > 0 }, { Length: > 0 }, { Length: > 0 }] && Kinds.Contains(kind, StringComparer.Ordinal))
                    joins.Add((at, position, kind, parts));
                else
                {
                    words[at].Add(new(Short(line), PromptSteps.Dropped, "it could not be read", string.Empty, []));
                    continue;
                }
                read = true;
            }
            if (!read)
                return null;
        }
        var edges = new List<Edge>();
        int dropped = 0;
        foreach (var (reply, place, kind, parts) in joins)
        {
            string source = parts[1].ToLowerInvariant(), verb = parts[2].ToLowerInvariant(), target = parts[3].ToLowerInvariant();
            bool denied = verb.StartsWith(NotWord, StringComparison.Ordinal);
            var edge = new Edge(place, source, denied ? verb[NotWord.Length..].Trim() : verb, target, kind, denied);
            var missing = new[] { parts[1], parts[3] }.Where(end => !nodes.ContainsKey(end.ToLowerInvariant())).Distinct(StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
            {
                dropped++;
                words[reply].Add(new(Short(string.Join(" | ", parts.Skip(1))), PromptSteps.Dropped, $"{string.Join(" and ", missing.Select(Short))} is no node it gave", string.Empty, []));
            }
            else if (!edges.Any(each => each with { Position = place } == edge))
                edges.Add(edge);
        }
        return new Reading(nodes.Values.ToList(), edges, words) { JoinsDropped = dropped };
    }

    // How a line was said and what it holds; no kind when it opens with none, and the parts alone.
    private static (string Kind, string[] Parts) Parted(string line)
    {
        int colon = line.IndexOf(':'), bar = line.IndexOf('|');
        bool opens = colon >= 0 && (bar < 0 || colon < bar);
        return (opens ? line[..colon].Trim().ToLowerInvariant() : string.Empty, line[(opens ? colon + 1 : 0)..].Split('|').Select((part, at) => at == 0 ? part.Trim().ToLowerInvariant() : part.Trim()).ToArray());
    }

    private static string Short(string text) => text.Length <= LongestShown ? text : text[..LongestShown];

    private static List<string> WordsIn(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+", RegexOptions.CultureInvariant).Select(word => word.Value).ToList();

    private static List<string> Talking(string person) => [.. WordsIn(person), ChunkQuestions.Eve.ToLowerInvariant()];

    // Whether a node is only one of the two talking, whose name is in few memories or nearly all of them.
    public static bool IsTalking(string name, string person) => WordsIn(name).All(Talking(person).Contains);

    // Which of a turn's memories a node stands on, by their place: those that say its name; where none does, those that say the most of its own words, since the prompt may name a thing in words nobody
    // said, such as "hand picture" for a picture of the hand. A short word and the names of the two talking count for nothing there.
    public static IReadOnlyList<int> ChunksOf(string name, IReadOnlyList<string> chunks, string person)
    {
        var said = Enumerable.Range(0, chunks.Count).Where(at => NodeJudging.Saying(chunks[at], name).Length > 0).ToList();
        if (said.Count > 0)
            return said;
        var own = OwnWords(name, person);
        var held = chunks.Select(chunk => WordsIn(chunk).ToHashSet(StringComparer.Ordinal)).Select(words => own.Count(forms => forms.Any(words.Contains))).ToList();
        int most = held.DefaultIfEmpty(0).Max();
        return most == 0 ? [] : Enumerable.Range(0, chunks.Count).Where(at => held[at] == most).ToList();
    }

    // The words of its own a thing is looked for by when nothing says its name, each in every form it may be said in; recall's query goes by these same ones.
    public static IReadOnlyList<IReadOnlyList<string>> OwnWords(string name, string person)
        => WordsIn(name).Where(word => word.Length >= ShortestWord).Except(Talking(person), StringComparer.Ordinal)
            .Select(word => (IReadOnlyList<string>)PluralForms.SingularsOf(word).Concat(PluralForms.PluralsOf(word)).Prepend(word).Distinct(StringComparer.Ordinal).ToList()).ToList();

    // Where a thing was said, found as its memories are; where nothing says even a word of it, all that was said.
    public static string SayingOf(string name, string text, string person)
    {
        if (NodeJudging.Saying(text, name) is { Length: > 0 } said)
            return said;
        var sentences = NodeJudging.Sentences(text);
        var found = ChunksOf(name, sentences, person).Take(NodeJudging.MostSayings).Select(at => Short(sentences[at])).ToList();
        return found.Count > 0 ? string.Join(" / ", found) : Short(text);
    }
}
