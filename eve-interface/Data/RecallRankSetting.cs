using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// One recall number kept as a Heuristics row in its Threshold column, read by Enrich on the next turn; the shape the
// paddings share, so another such setting is an instance rather than a class.
public sealed class RecallRankSetting
{
    // Bronze Padding: the transcripts before a new one shown to the live chunker, read and never chunked, so "it" or a bare "yes" can say what it
    // means. decision-a-memory-is-made-with-what-was-said-around-it
    public static RecallRankSetting BronzePadding { get; } = new(
        "chunkBronzePadding", "bronze padding", 1.0, 0.0, 3.0,
        "How many of the person's transcripts before a new one the live chunker reads beside it, both sides, to tell what words like it, " +
        "them and yes point to; they are never chunked. Zero reads none.", HeuristicStages.Chunk, whole: true);

    // Silver Padding: Re-Chunk runs after the conversation, so it can read the transcripts after a chunk's own as well as those before.
    public static RecallRankSetting SilverPaddingBefore { get; } = new(
        "chunkSilverPaddingBefore", "silver padding before", ChunkRechunking.TurnsBefore, 0.0, 5.0,
        "How many of the person's transcripts before a Bronze chunk's own Re-Chunk reads beside it to make it stand alone.", HeuristicStages.Chunk, whole: true);

    public static RecallRankSetting SilverPaddingAfter { get; } = new(
        "chunkSilverPaddingAfter", "silver padding after", 0.0, 0.0, 5.0,
        "How many of the person's transcripts after a Bronze chunk's own Re-Chunk reads beside it to make it stand alone.", HeuristicStages.Chunk, whole: true);

    // Whether a turn's Silver is made as its Bronze lands: off until the owner says so, and a row like the others, so turning it on is no deploy.
    public static RecallRankSetting SilverFollowsBronze { get; } = new(
        "silverFollowsBronze", "Silver following Bronze", 0.0, 0.0, 1.0,
        "One makes a turn's Silver as soon as its Bronze lands, its memories by the Silver Chunk prompts in use and its nodes by Silver Node's two; zero makes none.", HeuristicStages.Chunk, whole: true);

    // Whether the Bronze Node prompt reads eve's side too; the person's alone names things better and costs half.
    public static RecallRankSetting BronzeNodeReadsEve { get; } = new(
        "bronzeNodeReadsEve", "Bronze Node reading eve", 0.0, 0.0, 1.0,
        "One has the Bronze Node prompt, while it is in use, name the things in what eve answered as well as in what was said to her; zero leaves hers to the dictionary.", HeuristicStages.Chunk, whole: true);

    // Whether everyone who reads Bronze nodes reads the prompt's where it has any. decision-bronze-nodes-stand-beside-the-dictionaries-rows
    public static RecallRankSetting BronzeNodesFromPrompt { get; } = new(
        "bronzeNodesFromPrompt", "Bronze nodes from the prompt", 0.0, 0.0, 1.0,
        "One has recall, the graph and Silver go by the things the Bronze Node prompt named, in every turn it has read, and by the dictionary's words in the rest; zero goes by the dictionary's alone.", whole: true);

    // Whether what is said is kept before it is answered: a row like the others, so turning it off is no deploy. decision-a-prompt-is-kept-the-moment-it-is-said
    public static RecallRankSetting PromptKept { get; } = new(
        "promptKeptAtOnce", "keeping a prompt at once", 0.0, 0.0, 1.0,
        "One makes what was said into Bronze, its chunks and its nodes, as soon as it is said; zero waits for the answer.", HeuristicStages.Chunk, whole: true);

    // Whether the clock makes Gold: off until the owner says so. When it was turned on is where it begins, so nothing older is gone back over.
    public static RecallRankSetting GoldOnSchedule { get; } = new(
        "goldOnSchedule", "Gold on a schedule", 0.0, 0.0, 1.0,
        "One has the five-minute clock look back from each new Silver memory and keep the Gold the Gold Chunk prompts in use make of it, from when it was turned on; zero makes none.", HeuristicStages.Chunk, whole: true);

    public static RecallRankSetting GoldNodesOnSchedule { get; } = new(
        "goldNodesOnSchedule", "Gold nodes on a schedule", 0.0, 0.0, 1.0,
        "One has the five-minute clock put each new Silver node in the Gold node of its thing, by Gold Node's two prompts, from when it was turned on; zero makes none.", HeuristicStages.Chunk, whole: true);

    // How many older turns a day the clock reads into nodes: none until the owner says, since each costs a few small calls. decision-older-turns-get-their-nodes-a-family-at-a-time
    public static RecallRankSetting NodeBackfillTurns { get; } = new(
        "nodeBackfillTurns", "older turns a day", 0.0, 0.0, 2000.0,
        "How many turns said before the Bronze Node prompt the five-minute clock has it and Silver Node read in a day, a word and its family at a time; zero reads none.", HeuristicStages.Chunk, whole: true);

    // Whether recall goes through the nodes, as the Memory Rule Set draws it, or scores every memory. decision-recall-uses-only-what-the-recall-rule-set-shows
    public static RecallRankSetting ThroughNodes { get; } = new(
        "recallThroughNodes", "recall through nodes", 0.0, 0.0, 1.0,
        "One reads only the memories tied to the nodes a prompt's nouns and places match, by the Memory Rule Set's rules alone; zero scores every memory.", whole: true);

    // The page draws no line a node must pass, so this stands where eighteen askings of December 29, 2026 left the owner to choose: 0.5 let strangers in, 0.8 lost a misspelt name.
    public static RecallRankSetting NodeScore { get; } = new(
        "recallNodeScore", "node score", 0.7, 0.0, 1.0,
        "How close a node must come to a noun or place of the prompt, by cosine, for the memories tied to it to be read.");

    // Whether a Bronze line silver turned down is left out of recall and the graph, one switch for those a prompt dropped and one for those refused to the end, since a true one may only be unnamed.
    // decision-silver-controls-the-quality-of-bronze
    public static RecallRankSetting DroppedLeftOut { get; } = new(
        "leaveOutDropped", "leaving out what Silver dropped", 0.0, 0.0, 1.0,
        "One leaves out of recall and the graph each Bronze line behind a memory a Silver Chunk prompt dropped; zero leaves them in.", whole: true);

    public static RecallRankSetting RefusedLeftOut { get; } = new(
        "leaveOutRefused", "leaving out what Silver refused", 0.0, 0.0, 1.0,
        "One leaves out of recall and the graph each Bronze line behind a memory still refused when the last Silver Chunk prompt was done; zero leaves them in.", whole: true);

    public string HeuristicId { get; }
    public string Noun { get; }
    public double Default { get; }
    public double Least { get; }
    public double Most { get; }
    public string Text { get; }
    public string Stage { get; }

    // A count of transcripts is whole: 1.5 of one is refused rather than rounded where nobody sees it.
    public bool Whole { get; }

    private RecallRankSetting(string heuristicId, string noun, double defaultValue, double least, double most, string text, string stage = HeuristicStages.Enrich, bool whole = false)
    {
        Stage = stage;
        Whole = whole;
        HeuristicId = heuristicId;
        Noun = noun;
        Default = defaultValue;
        Least = least;
        Most = most;
        Text = text;
    }

    public string LiveQuery => RecallSetting.LiveQuery(HeuristicId);

    public sealed record Version(double Value, DateTimeOffset? Timestamp, string Reason, string Source);

    public Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                return new Version(value, row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    public bool IsUnchanged(string typed, Version? live)
        => double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
           && Math.Abs(value - (live?.Value ?? Default)) < 0.0001;

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public string? Problem(string typed, string reason, out double value)
    {
        value = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return $"\"{typed}\" is not a number, so the {Noun} cannot be saved.";

        if (value < Least || value > Most)
            return $"The {Noun} must be from {Least.ToString("0.0", CultureInfo.InvariantCulture)} to {Most.ToString("0.0", CultureInfo.InvariantCulture)}.";

        if (Whole && Math.Abs(value - Math.Round(value)) > 0.0001)
            return $"The {Noun} is a count of transcripts, so it must be a whole number.";

        return null;
    }

    public string AppendCommand(double value, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, value.ToString("0.####", CultureInfo.InvariantCulture), reason, at, Stage);

    // The live value as a whole count, its default when none is saved, kept inside its bounds.
    public int Count(IReadOnlyList<KustoRow> rows)
        => (int)Math.Round(Math.Clamp(Read(rows)?.Value ?? Default, Least, Most), MidpointRounding.ToEven);
}
