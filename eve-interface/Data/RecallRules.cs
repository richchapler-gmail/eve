using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// Whose word a rule stands on: the owner's page, something he asked for, a question he has been asked and not answered, or nobody's.
public enum RecallRuleWord { OnThePage, AskedFor, Waiting, NotAsked }

// One rule recall goes by: its name, the day it went in where that is known, whose word it stands on, the decision that records it, and what it does in one
// plain sentence, given the live bar and the most packed.
public sealed record RecallRule(string Name, string Since, RecallRuleWord Word, string DecisionId, Func<double, int, string> Does)
{
    // The kind of memory it leaves out, for a rule that goes by the kind.
    public string Kind { get; init; } = string.Empty;

    // The setting on the Packing page its number is set by, and that number as its sentence says it; empty for a rule with nothing to set.
    public string Setting { get; init; } = string.Empty;
    public Func<double, int, string> Number { get; init; } = (_, _) => string.Empty;
}

// Every rule that decides which memories come back, read by recall itself and by the Rules page, so one taken out of All stops acting and one that acts is seen.
// decision-recall-uses-only-what-the-recall-rule-set-shows
public static class RecallRules
{
    private const string RuleSet = "decision-recall-uses-only-what-the-recall-rule-set-shows";
    private const string EachPrompt = "decision-each-prompt-chunk-is-recalled-for";

    public static readonly RecallRule CosineSimilarity = new(RecallList.CosineSimilarity, "2026-12-28", RecallRuleWord.OnThePage, "decision-memories-are-matched-by-cosine-similarity-alone",
        (_, _) => "Every memory gets one score, how close its meaning is to what you said, from 0 to 1. The closest come first, and nothing else changes a score.");

    public static readonly RecallRule Bar = new("Lowest Score", "2026-10-16", RecallRuleWord.OnThePage, "decision-vector-recall-is-scored-in-kql-against-a-heuristics-threshold",
        (bar, _) => $"A memory has to score {Shown(bar)} or more.") { Setting = "similarityThreshold", Number = (bar, _) => Shown(bar) };

    public static readonly RecallRule StandsOut = new("Stands Out", "2026-12-23", RecallRuleWord.OnThePage, RuleSet,
        (_, _) => $"It also has to score {RecallList.PackDeviations} standard deviations or more over the average of every memory's score.");

    public static readonly RecallRule MostPacked = new("Most Packed", "2026-12-23", RecallRuleWord.OnThePage, RuleSet,
        (_, cap) => $"At most {cap} come back for each part of what you said.") { Setting = "mostPacked", Number = (_, cap) => cap.ToString(CultureInfo.InvariantCulture) };

    public static readonly RecallRule PurerFirst = new("Gold Before Silver", "2026-12-21", RecallRuleWord.OnThePage, RuleSet,
        (_, _) => "When two score the same, Gold goes before Silver, and Silver before Bronze.");

    public static readonly RecallRule EachPart = new("Split And Map", "2026-12-22", RecallRuleWord.OnThePage, EachPrompt,
        (_, _) => $"A long message is split into child prompts, {ChunkPrompt.MostChunks} at most, and each brings back its own memories, all at once.");

    public static readonly RecallRule IgnoreFigurative = new("Ignore Figurative", "2026-12-27", RecallRuleWord.OnThePage, "decision-a-joke-is-kept-and-never-remembered",
        (_, _) => "What wasn't meant word for word, such as a joke, sarcasm or a saying, isn't brought back.") { Kind = ChunkKinds.Figurative };

    public static readonly RecallRule GoldOnce = new("Gold Said Twice", "2026-12-25", RecallRuleWord.AskedFor, "decision-a-gold-fact-is-shown-once",
        (_, _) => "The same thing kept twice in Gold comes back once.");

    public static readonly RecallRule Hides = new("Takes Their Place", "2026-12-28", RecallRuleWord.AskedFor, RuleSet,
        (_, _) => "Gold is matched first, then Silver, then Bronze, and a memory doesn't come back beside the one that was made from it, whichever is closer.");

    public static readonly RecallRule EnoughToMeasure = new("Enough To Measure", "2026-12-23", RecallRuleWord.NotAsked, string.Empty,
        (_, _) => $"With fewer than {RecallList.FewestToMeasure} memories to compare, Stands Out isn't used, since the average of so few says little.");

    public static readonly RecallRule OnceOnly = new("Merge", "2026-12-22", RecallRuleWord.OnThePage, RuleSet,
        (_, _) => "A memory two child prompts both want comes back once, for the one it is closer to.");

    public static readonly RecallRule MostSaidFirst = new("Most Said First", "2026-12-22", RecallRuleWord.NotAsked, string.Empty,
        (_, _) => "When two Gold or two Silver memories score the same, the one said in more turns goes first.");

    public static readonly RecallRule Questions = new("Old Questions", "2026-12-17", RecallRuleWord.NotAsked, string.Empty,
        (_, _) => "A question asked before isn't brought back, since it sounds most like the one you're asking and answers nothing.") { Kind = ChunkKinds.Question };

    public static readonly RecallRule NotKnown = new("Answers Not Known", "2026-11-25", RecallRuleWord.NotAsked, "decision-a-turn-eve-could-not-answer-is-not-recalled",
        (_, _) => "An answer where eve said she didn't know isn't brought back.");

    public static readonly RecallRule TakenBack = new("Answers Taken Back", "2026-12-24", RecallRuleWord.NotAsked, "decision-an-answer-taken-back-is-left-out-when-memory-is-read",
        (_, _) => "When eve gave nearly the same answer twice within a minute, only the later one counts.");

    public static readonly RecallRule Misread = new("Lines Found Wrong", "2026-12-24", RecallRuleWord.NotAsked, "decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall",
        (_, _) => "A line found to say what nobody said isn't brought back, nor a model's own thinking that was kept by mistake.");

    public static readonly RecallRule TurnedDown = new("Turned Down By Silver", "2026-12-31", RecallRuleWord.AskedFor, "decision-silver-controls-the-quality-of-bronze",
        (_, _) => "While Leave Out What Silver Dropped or Leave Out What Silver Refused is on, a Bronze line behind such a memory isn't brought back.");

    public static readonly RecallRule NotItself = new("Not This Message", string.Empty, RecallRuleWord.NotAsked, string.Empty,
        (_, _) => "The message being answered isn't brought back to itself.");

    public static readonly RecallRule ClosestRead = new("Closest Looked At", string.Empty, RecallRuleWord.NotAsked, string.Empty,
        (_, _) => $"Only the closest are looked at, {ChunkRecall.MostShown} for each part of what you said.");

    // In the order the page lists them: cosine similarity over the rest, then by whose word each stands on.
    public static readonly IReadOnlyList<RecallRule> All =
    [
        CosineSimilarity, Bar, StandsOut, MostPacked, PurerFirst, EachPart, IgnoreFigurative, GoldOnce, Hides, EnoughToMeasure, OnceOnly, MostSaidFirst, Questions, NotKnown, TakenBack, Misread, TurnedDown, NotItself, ClosestRead,
    ];

    // What the parts of a prompt are recalled for: each on its own, or the prompt whole.
    public static IReadOnlyList<string> Parts(string prompt, IReadOnlyList<RecallRule>? rules = null)
        => (rules ?? All).Contains(EachPart) ? ChunkPrompt.Split(prompt) : [prompt];

    // The memories left once the answers taken back are out.
    public static IReadOnlyList<ChunkCandidate> Standing(IReadOnlyList<ChunkCandidate> memories, IReadOnlySet<string> replaced, IReadOnlyList<RecallRule>? rules = null)
        => (rules ?? All).Contains(TakenBack) ? ReplacedTurns.Standing(memories, replaced) : memories;

    // The latest row of each decision a rule names, read beside the settings so the page shows the words as they are recorded and none are kept in the code.
    public static string DecisionsQuery => DecisionsTable.NamedQuery(All.Select(rule => rule.DecisionId).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList());

    public static JsonArray Answer(double bar, int cap, IReadOnlyList<Decision> decisions, IReadOnlyList<RecallRule>? rules = null)
        => new((rules ?? All).Select(rule =>
        {
            var decision = decisions.FirstOrDefault(each => each.DecisionId == rule.DecisionId && each.Status == DecisionsTable.InForce);
            return (JsonNode?)new JsonObject
            {
                ["name"] = rule.Name, ["does"] = rule.Does(bar, cap), ["since"] = rule.Since, ["word"] = Shown(rule.Word), ["first"] = rule == CosineSimilarity,
                ["setting"] = rule.Setting, ["number"] = rule.Number(bar, cap),
                ["decision"] = decision is null ? null : DecisionsTable.Json(decision),
            };
        }).ToArray());

    private static string Shown(double bar) => bar.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Shown(RecallRuleWord word) => word switch
    {
        RecallRuleWord.OnThePage => "On The Memory Rule Set",
        RecallRuleWord.AskedFor => "You Asked For It",
        RecallRuleWord.Waiting => "Waiting For Your Word",
        _ => "Nobody Has Asked You",
    };
}
