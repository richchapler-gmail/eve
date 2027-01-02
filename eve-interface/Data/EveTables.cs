namespace maas.Data;

using System;
using System.Collections.Generic;

// The Data Explorer table names, in one place: decision-data-explorer-names-and-escaping-are-declared-once.
// A misspelt name in a counting read returns zero from a query that succeeded, which reads as a healthy idle system.
public static class EveTables
{
    public const string Transcripts = "Transcripts";

    // The one table every pipeline writes to: decision-logs-is-one-table-typed-by-a-row-value.
    public const string Logs = "Logs";

    // One row per noun occurrence, linked to the transcript turn and speaker that supplied it.
    public const string Nodes = "Nodes";

    // Every place every place source holds, read as one, as Words reads the lexicons; a function, so a source not loaded is simply absent. The
    // places a turn names are its place nodes in Nodes.
    public const string Locations = "Locations";

    // Distinct noun identities and first/last occurrence times, materialized from Nodes.
    public const string NodeFirstAndLastSeen = "NodeFirstAndLastSeen";

    // Each turn's nouns and places as it said them, and each distinct text's vector once.
    public const string TranscriptEntities = "TranscriptEntities";
    public const string EntityVectors = "EntityVectors";

    // What enrich_prompt packed for each prompt, a row each, since send_event does not carry it.
    public const string PackedPrompts = "PackedPrompts";

    // A model's summary of a benchmark's history turn, kept by a checksum of what it was asked: decision-a-benchmark-turn-is-summarized-once-ever
    public const string SummaryCache = "SummaryCache";

    // Each fact of each speaker's summary, a row each with its own vector.
    public const string Chunks = "Chunks";

    // Silver, Re-Chunk: each Bronze chunk made to stand alone, its subject named, a version a row and a SilverId's newest current.
    public const string SilverChunks = "SilverChunks";

    // What Re-Chunk kept out of Silver, each with the gate it failed.
    public const string SilverQuarantine = "SilverQuarantine";

    // Gold: what is so of one subject and topic, from one memory or several, a version a row and a GoldId's newest current; and, until they are retired, a subject's distilled facts, its newest distillation current.
    public const string GoldChunks = "GoldChunks";

    // Each look back from a memory for others of the same matter, with those it was compared with, so none is paid for twice.
    public const string GoldComparisons = "GoldComparisons";

    // Silver's verdict on each word of the graph read where it was said: whether it was a thing there, and why not.
    public const string NodeVerdicts = "NodeVerdicts";

    // What the Bronze Node prompt names in a turn and how those join, a row each, beside Nodes and Edges, which the dictionaries fill.
    // decision-bronze-nodes-stand-beside-the-dictionaries-rows
    public const string BronzeNodes = "BronzeNodes";
    public const string BronzeEdges = "BronzeEdges";

    // The types a node can be, as rows a person can add to: see NodeTypeTable.
    public const string NodeTypes = "NodeTypes";

    // The nodes above Bronze, a version a row and an id's newest current: a thing with its duplicates joined, and the thing itself with every name for it.
    public const string SilverNodes = "SilverNodes";
    public const string SilverEdges = "SilverEdges";
    public const string GoldNodes = "GoldNodes";
    public const string GoldEdges = "GoldEdges";

    // What each prompt did to a turn's memories and words, a step a row in the order they ran, sent with what they made.
    public const string PromptSteps = "PromptSteps";

    // One row per verb occurrence with the nearest noun on either side in its sentence.
    public const string Edges = "Edges";
    // The update policy functions that fill Nodes and Edges, named here so a purge in the function app runs the same rule.
    public const string NodesFunction = "fnNodesFromTranscripts";
    public const string PromptNodesFunction = "find_prompt_nodes";
    public const string EdgesFunction = "fnEdgesFromTranscripts";

    // The customer-facing kind is the name of what reads every source of it, Words and Locations, and each source is the kind and its own name.
    // decision-every-kind-of-term-has-one-shape
    public const string LexiconTreebank = "Words_Treebank";
    public const string LexiconWordNet = "Words_WordNet";
    public const string LexiconWiktionary = "Words_Wiktionary";
    public const string LexiconBrown = "Words_Brown";
    // The places GeoNames holds, apart from the four word lexicons, so fnParse never reads a place as a word's part.
    public const string LexiconGeoNames = "Locations_GeoNames";
    // The four read as one, a function rather than a table, so a lexicon not loaded or purged is simply absent.
    public const string Lexicon = "Words";

    public const string ExcludedWords = "ExcludedWords";

    // One row per model API call, holding token counts and no money: decision-costs-store-tokens-and-money-is-derived-on-read.
    public const string Costs = "Costs";

    // What a model's tokens cost from the date that price took effect, created empty because there is no default rate anywhere in this codebase.
    // An empty table reads as unpriced, which cannot be mistaken for a measurement. See CostRateTable.
    public const string Rates = "Rates";

    // What Azure billed per resource and meter per day, and what Anthropic billed per model and line per day, written only by the costs pipeline.
    // Append-only, so a restated day is a newer capture: decision-a-cost-capture-rereads-a-trailing-window-and-readers-take-the-latest.
    public const string AzureCosts = "AzureCosts";

    public const string AnthropicCosts = "AnthropicCosts";

    // Which model each stage of a turn ran on; separate from Transcripts so what was said does not change shape
    // for every new setting.
    public const string TurnConfigurations = "TurnConfigurations";

    // The heuristics Analyze and Enrich run on, as live rows rather than constants in the functions, so a
    // heuristic can be added or retired without republishing. Seeded by the schema step.
    public const string Heuristics = "Heuristics";

    // One row per entry per heuristic version, so a word list is rows a query joins to rather than a literal it carries.
    // Position keeps the order the person saved.
    public const string HeuristicEntries = "HeuristicEntries";

    // Every saved version of every instruction packed into each prompt, written through set_instruction and seeded by the deploy.
    // decision-instructions-are-packed-into-every-prompt
    public const string Instructions = "Instructions";

    // Every saved version of the words of each prompt a job sends, written through set_prompt and given its first version by the deploy: see PromptTable.
    public const string Prompts = "Prompts";

    // The name each person's assistant goes by, written from the header's pencil and read by enrich_prompt: see AssistantNames.
    public const string AssistantNames = "AssistantNames";

    // Each person's own dictionary, the words their prompts keep as typed, written through set_dictionary_words: see DictionaryWordsTable.
    public const string DictionaryWords = "DictionaryWords";

    // Every saved version of every evaluation, written only by the Evaluations tab: decision-test-cases-are-versioned-rows-in-data-explorer.
    public const string Evaluations = "Evaluations";

    // A trial's states and each step attempt's, append-only and read latest-row-wins; the measurement a scorer will read.
    // decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
    public const string Trials = "Trials";

    public const string TrialSteps = "TrialSteps";

    // Each run of an evaluation, Evaluations' counterpart: one row per state, append-only and read latest-row-wins, written at Play and when its last trial finishes.
    // decision-a-run-is-a-row-of-its-own-beside-its-evaluation
    public const string Runs = "Runs";

    // Every saved version of every queue item, eve's and the owner's, append-only and read latest-row-wins, so an item's whole history is kept.
    // decision-the-queue-is-a-table-of-items-each-kept-whole
    public const string QueueItems = "QueueItems";

    // A thumb up or down on an evaluation answer, append-only and read latest-row-wins per answer.
    // decision-an-answer-gets-a-thumb-and-nothing-more
    public const string Thumbs = "Thumbs";

    // Every decision, the owner's and the build's, append-only and read latest-row-wins, so a decision's history is kept and nobody re-argues it.
    // decision-decisions-are-a-table-of-their-own
    public const string Decisions = "Decisions";

    // eve's journal, her own thoughts in her own words, which she alone curates; append-only, a correction a new entry naming the one it corrects.
    // decision-eve-keeps-a-journal-of-her-own
    public const string Journal = "Journal";

    // A card for each type and function of eve's own code, with what it calls, written whole by every deploy and holding nothing a person said.
    // decision-the-code-index-is-made-from-the-code-at-every-deploy
    public const string Code = "Code";

    // Each photo's words and where its picture is kept, append-only and read latest-row-wins, found by the meaning of its words.
    // decision-a-photo-is-one-row-found-by-its-words
    public const string Photos = "Photos";

    // Each finished run's results report and its evaluation's, in one form, JSON in parts; append-only and kept by a purge.
    // decision-a-results-report-is-one-form-kept-in-data-explorer
    public const string Reports = "Reports";

    // One row per judged answer: LongMemEval's yes or no and the four criteria, append-only, written by a trial's Judge step.
    // decision-the-response-judge-grades-each-benchmark-answer-once
    public const string Judgments = "Judgments";

    // Every benchmark's questions, one row per question per set, each with its Benchmark, its own category and a common Type; and every
    // benchmark's conversations, one row per turn of each distinct session, stored once however many questions replay it.
    // decision-every-benchmark-shares-one-questions-table-and-one-conversations-table
    public const string Questions = "Questions";
    // The question set versions made after v1 by regenerating on Question Sets.
    public const string QuestionSetVersions = "QuestionSetVersions";

    public const string Conversations = "Conversations";

    // Each benchmark question's history as exchanges, staged once and owned by no person, the master copy a trial's history is taken from.
    // decision-a-benchmark-is-staged-once-and-copied-on-demand
    public const string StagedBenchmarkTurns = "StagedBenchmarkTurns";

    // Benchmark questions whose expected answer is disputed, kept apart from the benchmark's tables so a reload never touches them.
    // decision-contested-questions-are-a-table-of-their-own-that-every-draw-reads
    public const string ContestedQuestions = "ContestedQuestions";

    // The Event Hub's landing table, named here as well as on DataExplorerTables so the function app's purge can name it without the deploy code.
    public const string EventHubRecords = "EventHubRecords";

    // What the backup leaves out, each with why. Every other table is copied, so one made later is backed up with nobody remembering it.
    // decision-every-table-is-backed-up-unless-it-is-named-with-a-reason
    public static IReadOnlyDictionary<string, string> NotExported { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [EventHubRecords] = "kept a day, and only on its way into the other tables",
        [Code] = "written whole by every deploy",
        [Logs] = "the record of what ran and nothing that was made, and the one that grows fastest",
    };

    // Made by the first Import that needs them and so declared by no deploy row; one not made yet has nothing to copy.
    public static IReadOnlyList<string> MadeByImport { get; } = [Questions, Conversations, QuestionSetVersions];

    // Replaced whole or emptied a set at a time by an Import, so each is copied whole again when it has changed rather than added to every hour.
    public static IReadOnlyList<string> ReplacedWholeTables { get; } =
        [LexiconTreebank, LexiconWordNet, LexiconWiktionary, LexiconBrown, LexiconGeoNames, Questions, Conversations, QuestionSetVersions, StagedBenchmarkTurns];
}
