using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// One benchmark set's file, LoCoMo's rewritten into LongMemEval's shape before it loads; Batches is how many passes its split takes, so no one
// query on the one-node cluster holds a whole M file's sessions at once.
public sealed record LongMemEvalFlavor(string Id, string Name, string FileName, string Description, int Batches, string Benchmark = LongMemEvalEvaluation.BenchmarkName, string? SourceUrl = null)
{
    // "LongMemEval Oracle", or "LoCoMo" where the set is the whole benchmark.
    public string Title => Name == Benchmark ? Name : $"{Benchmark} {Name}";

    // The status bar's line for work on the set, "Importing MemoryAgentBench, 'Conflict Resolution'", or "Importing LoCoMo" where the set is the
    // whole benchmark.
    public string ActivityLine(string action)
    {
        string doing = action switch { "Download" => "Downloading", "Import" => "Importing", "Stage" => "Staging", "Purge" => "Purging", _ => action };
        return Name == Benchmark ? $"{doing} {Benchmark}" : $"{doing} {Benchmark}, '{Name}'";
    }

    // How many questions the set's publication says it holds, for the card before anything is downloaded; LoCoMo's counts its answered ones,
    // the adversarial left out as the rewrite leaves them.
    public int PublishedQuestions { get; init; }

    // A second file a set needs beside its own, downloaded into the same folder: PerLTQA keeps its questions and its memories apart.
    public string? CompanionUrl { get; init; }

    // One set from each benchmark that the dissertation's question sets are drawn from: the setting its studies report on, at the smallest size
    // that tests memory rather than the context window. eve-documentation/DECISIONS.md#decision-the-base-five-are-one-set-from-each-benchmark
    public bool IsBase { get; init; }

    public string? CompanionFileName => CompanionUrl is null ? null : CompanionUrl[(CompanionUrl.LastIndexOf('/') + 1)..];

    // Where the file is read from, as the card names it: Hugging Face for LongMemEval's own sets, the host of a set's own URL otherwise.
    public string SourceName => SourceUrl is null || SourceUrl.Contains("huggingface", StringComparison.OrdinalIgnoreCase) ? "Hugging Face"
        : SourceUrl.Contains("github", StringComparison.OrdinalIgnoreCase) ? "GitHub" : new Uri(SourceUrl).Host;

    // LoCoMo is rewritten as LongMemEval instances first; the rewrite is what is uploaded, and its count is the set's question count.
    public bool IsConverted => Benchmark != LongMemEvalEvaluation.BenchmarkName;

    public string LoadedFileName => IsConverted ? System.IO.Path.ChangeExtension(FileName, ".longmemeval.json") : FileName;
}

// One turn of one chat session, as the benchmark wrote it; HasAnswer marks a turn that holds the evidence.
public sealed record LongMemEvalTurn(int TurnIndex, string Role, string Content, bool HasAnswer);

// One question as stored: the sessions it replays are named by id, date and content key, in the benchmark's order.
public sealed record LongMemEvalQuestion(
    string Flavor,
    string QuestionId,
    string QuestionType,
    bool IsAbstention,
    string Question,
    string Answer,
    string QuestionDate,
    IReadOnlyList<string> SessionIds,
    IReadOnlyList<string> SessionDates,
    IReadOnlyList<string> SessionKeys,
    IReadOnlyList<string> AnswerSessionIds,
    int TurnCount)
{
    public int SessionCount => SessionIds.Count;
}


// LongMemEval as Eve stores it: the files its page downloads, the rows an import adds to Questions and Conversations, and the reads its page makes.
// eve-documentation/DECISIONS.md#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions
public static class LongMemEvalPublication
{
    public const string SourceRepository = "xiaowu0162/longmemeval-cleaned";
    public const string SourcePage = "https://huggingface.co/datasets/" + SourceRepository;

    public const string InstancesSchema = "Flavor:string, Instance:dynamic";

    // An M instance carries hundreds of sessions, several MB, past the 1 MB a cell holds by default.
    public const string InstanceEncoding = "BigObject32";

    public const string AbstentionSuffix = "_abs";

    public static IReadOnlyList<LongMemEvalFlavor> Flavors { get; } =
    [
        new("oracle", "Oracle", "longmemeval_oracle.json", "only the sessions that hold the evidence", 1) { PublishedQuestions = 500, IsBase = true },
        new("s", "S", "longmemeval_s_cleaned.json", "about 115K tokens of history per question", 1) { PublishedQuestions = 500 },
        new("m", "M", "longmemeval_m_cleaned.json", "about 500 sessions of history per question", 10) { PublishedQuestions = 500 },
        new("locomo", "LoCoMo", "locomo10.json", "10 conversations between two people, up to 35 sessions each, 1,540 questions", 2,
            LoCoMoConversion.Benchmark, "https://raw.githubusercontent.com/snap-research/locomo/main/data/locomo10.json") { PublishedQuestions = 1540, IsBase = true },
        MemoryAgentBench("mab-cr", "Conflict Resolution", "facts that change over a document, single- and multi-hop, 6K to 262K tokens", 3, 800) with { IsBase = true },
        MemoryAgentBench("mab-ar", "Accurate Retrieval", "facts looked up in long documents and novels, its LongMemEval copies left out", 10, 0),
        MemoryAgentBench("mab-ttl", "Test-Time Learning", "classification and recommendation learned from examples in the history", 10, 0),
        MemoryAgentBench("mab-lru", "Long-Range Understanding", "summaries and detective questions over whole books", 4, 0),
        new("perltqa", "PerLTQA", "perltqa_en_v2.json", "30 characters' profiles, relationships, events and dialogues, 8,593 questions, 277 on the one character with no memory left out", 4,
            PerLTQAConversion.Benchmark, "https://raw.githubusercontent.com/Elvin-Yiming-Du/PerLTQA/main/Dataset/en_v2/perltqa_en_v2.json")
        {
            PublishedQuestions = 8593,
            IsBase = true,
            CompanionUrl = "https://raw.githubusercontent.com/Elvin-Yiming-Du/PerLTQA/main/Dataset/en_v2/perltmem_en_v2.json"
        },
        BEAM("beam-100k", "about 100K tokens of conversation each, 20 conversations, 400 questions over ten abilities", 3, 400) with { IsBase = true },
        BEAM("beam-500k", "about 500K tokens of conversation each, 35 conversations, 700 questions over ten abilities", 8, 700),
        BEAM("beam-1m", "about 1M tokens of conversation each, 35 conversations, 700 questions over ten abilities", 15, 700)
    ];

    // A BEAM scale as a set: its conversations gathered from the repository at a fixed commit into one file, rewritten before it is uploaded.
    private static LongMemEvalFlavor BEAM(string id, string description, int batches, int questions)
    {
        string scale = BEAMConversion.Scales[id];
        return new(id, scale, $"beam_{scale}.json", description, batches, BEAMConversion.Benchmark, BEAMConversion.FileUrl(scale, 1, BEAMConversion.ChatFile))
        {
            PublishedQuestions = questions
        };
    }

    // A MemoryAgentBench part as a set: its parquet file on Hugging Face, rewritten before it is uploaded; a count of 0 is not published per part.
    private static LongMemEvalFlavor MemoryAgentBench(string id, string name, string description, int batches, int questions)
    {
        string split = MemoryAgentBenchConversion.Parts[id].Split;
        return new(id, name, MemoryAgentBenchConversion.FileName(split), description, batches, MemoryAgentBenchConversion.Benchmark, MemoryAgentBenchConversion.FileUrl(split))
        {
            PublishedQuestions = questions
        };
    }

    // The six types the benchmark names, in its own words and order.
    public static IReadOnlyList<string> QuestionTypes { get; } =
    [
        "single-session-user",
        "single-session-assistant",
        "single-session-preference",
        "multi-session",
        "temporal-reasoning",
        "knowledge-update"
    ];

    public static string FileUrl(LongMemEvalFlavor flavor) => flavor.SourceUrl ?? $"{SourcePage}/resolve/main/{flavor.FileName}";

    // Benchmark names whose questions a row is; QuestionType is the benchmark's own category and Type the common one (BenchmarkTypes).
    public static string ExpectedQuestionsSchema =>
        "Benchmark:string,Flavor:string,QuestionId:string,QuestionType:string,Type:string,IsAbstention:bool,Question:string,Answer:string,QuestionDate:string," +
        "SessionIds:dynamic,SessionDates:dynamic,SessionKeys:dynamic,AnswerSessionIds:dynamic,SessionCount:int,TurnCount:int," +
        "Revision:string,LoadedAt:datetime";

    public static string ExpectedTurnsSchema =>
        "Benchmark:string,SessionKey:string,TurnIndex:int,Role:string,Content:string,HasAnswer:bool,Revision:string,LoadedAt:datetime";

    private static string BenchmarkText(LongMemEvalFlavor flavor) => KustoText.Quote(flavor.Benchmark);

    // ---- loading it in bulk ----------------------------------------------------------------------------------

    public static LongMemEvalFlavor Flavor(string id) => Flavors.Single(flavor => flavor.Id == id);

    // Each set stages under its own names, so two sets loading never share a table.
    public static string InstancesTable(LongMemEvalFlavor flavor) => $"LongMemEval{TableWord(flavor)}Instances";

    // A set's name as a table name takes, letters and digits only: "Conflict Resolution" made ".drop table LongMemEvalConflict ResolutionInstances",
    // which Data Explorer refuses.
    private static string TableWord(LongMemEvalFlavor flavor) => new(flavor.Name.Where(char.IsLetterOrDigit).ToArray());

    public static string CreateStagingCommand(string table, string schema) => $".create table {table} ({schema})";

    public static string DropStagingCommand(string table) => $".drop table {table} ifexists";

    public static string InstanceEncodingCommand(LongMemEvalFlavor flavor)
        => $".alter column {InstancesTable(flavor)}.Instance policy encoding type='{InstanceEncoding}'";

    // Each element of the file's top-level array becomes one row, tagged with its set; the address is the uploaded file's.
    public static string IngestCommand(LongMemEvalFlavor flavor, string fileAddress)
        => BulkIngestCommands.IngestFromUrl(InstancesTable(flavor), fileAddress, "multijson",
           [new("Flavor", ConstantValue: flavor.Id), new("Instance", Path: "$")]);

    // Exact, never dcount: dcount estimates, and past a few hundred ids it is off by enough to fail the check; LoCoMo's 1,540 read as 1,546.
    // eve-documentation/DECISIONS.md#platform-dcount-is-an-estimate
    public static string StagedQuestionsQuery(LongMemEvalFlavor flavor)
        => $"{InstancesTable(flavor)} | summarize Count = count_distinct(tostring(Instance.question_id))";

    // The set's questions already in Questions from this revision, so a chunk skips them and an import that stopped picks up where it left off.
    public static string LoadedQuestionIdsQuery(LongMemEvalFlavor flavor, string revision)
        => $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor.Id)} and Revision == {KustoText.Quote(revision)} | distinct QuestionId";

    // A session's key is the hash of its turns as stored, so a session repeated across questions and sets is one set of turns.
    private const string SessionKeyExpression = "substring(hash_sha256(tostring(Session)), 0, 32)";

    // One batch's questions, chosen by a hash of the question id, so every batch is a fixed share however the file is ordered.
    private static string BatchFilter(LongMemEvalFlavor flavor, int batch)
        => flavor.Batches <= 1 ? string.Empty : $"| where hash(tostring(Instance.question_id), {flavor.Batches}) == {batch}\n";

    // Only sessions not already stored are added, so loading one set never rewrites the turns the others share.
    public static string AppendNewTurnsCommand(LongMemEvalFlavor flavor, int batch, string revision, DateTimeOffset loadedAt)
        => $".set-or-append async {EveTables.Conversations} <|\n" +
           $"{InstancesTable(flavor)}\n" +
           BatchFilter(flavor, batch) +
           "| mv-expand Session = Instance.haystack_sessions to typeof(dynamic)\n" +
           $"| extend SessionKey = {SessionKeyExpression}\n" +
           "| summarize Session = take_any(Session) by SessionKey\n" +
           $"| join kind=leftanti ({EveTables.Conversations} | distinct SessionKey) on SessionKey\n" +
           "| mv-expand with_itemindex = TurnIndex Turn = Session to typeof(dynamic)\n" +
           $"| project Benchmark = {BenchmarkText(flavor)}, SessionKey, TurnIndex = toint(TurnIndex), Role = tostring(Turn.role), Content = tostring(Turn.content), " +
           $"HasAnswer = coalesce(tobool(Turn.has_answer), false), Revision = {KustoText.Quote(revision)}, LoadedAt = {Timestamp(loadedAt)}";

    // One batch of a chunk's questions appended straight to Questions, so they are playable as soon as their chunk lands; a question already
    // there, from an earlier chunk, a retry or an import that stopped, is skipped, so each question is one row however often it is sent.
    public static string AppendQuestionsCommand(LongMemEvalFlavor flavor, int batch, string revision, DateTimeOffset loadedAt)
        => $".set-or-append async {EveTables.Questions} <|\n" +
           $"{InstancesTable(flavor)}\n" +
           BatchFilter(flavor, batch) +
           "| extend QuestionId = tostring(Instance.question_id)\n" +
           "| summarize Instance = take_any(Instance) by QuestionId\n" +
           $"| join kind=leftanti ({EveTables.Questions} | where Flavor == {KustoText.Quote(flavor.Id)} | project QuestionId) on QuestionId\n" +
           "| extend Sessions = Instance.haystack_sessions\n" +
           // A sorted input keeps make_list in the benchmark's order, so SessionKeys lines up with SessionIds and SessionDates.
           "| mv-apply with_itemindex = Position Session = Sessions to typeof(dynamic) on (\n" +
           "    sort by Position asc\n" +
           $"    | summarize SessionKeys = make_list({SessionKeyExpression}), TurnCount = sum(array_length(Session)))\n" +
           $"| extend QuestionType = tostring(Instance.question_type), IsAbstention = QuestionId endswith {KustoText.Quote(AbstentionSuffix)}\n" +
           $"| project Benchmark = {BenchmarkText(flavor)}, Flavor = {KustoText.Quote(flavor.Id)}, QuestionId, QuestionType, " +
           $"Type = {BenchmarkTypes.KqlCase(BenchmarkTypes.For(flavor.Benchmark), "QuestionType", "IsAbstention")}, IsAbstention, " +
           "Question = tostring(Instance.question), Answer = tostring(Instance.answer), QuestionDate = tostring(Instance.question_date), " +
           "SessionIds = Instance.haystack_session_ids, SessionDates = Instance.haystack_dates, SessionKeys, " +
           "AnswerSessionIds = Instance.answer_session_ids, SessionCount = toint(array_length(Sessions)), TurnCount = toint(TurnCount), " +
           $"Revision = {KustoText.Quote(revision)}, LoadedAt = {Timestamp(loadedAt)}\n" +
           $"| project {QuestionColumns}";

    // Every question but the set's, so a set purged from Benchmarks leaves the other sets as they were.
    public static string RemoveQuestionsCommand(LongMemEvalFlavor flavor)
        => $".set-or-replace async {EveTables.Questions} <|\n{EveTables.Questions} | where Flavor != {KustoText.Quote(flavor.Id)}";

    private static string QuestionColumns
        => string.Join(", ", ExpectedQuestionsSchema.Split(',').Select(column => column.Split(':')[0]));

    private const string ReferencedSessionKeys =
        "(" + EveTables.Questions + " | mv-expand SessionKey = SessionKeys to typeof(string) | distinct SessionKey)";

    // Turns that no question names any more, left behind when a revision dropped a session.
    public static string UnreferencedTurnsQuery
        => $"{EveTables.Conversations} | join kind=leftanti {ReferencedSessionKeys} on SessionKey | count";

    // Run only when UnreferencedTurnsQuery finds some, because it rewrites the whole table.
    public static string RemoveUnreferencedTurnsCommand
        => $".set-or-replace async {EveTables.Conversations} <|\n{EveTables.Conversations} | join kind=leftsemi {ReferencedSessionKeys} on SessionKey";

    // ---- what is already loaded ---------------------------------------------------------------------------

    public static string LoadedQuery
        => $"{EveTables.Questions} | summarize Questions = count() by Flavor, Revision";

    public static string TurnCountQuery => $"{EveTables.Conversations} | count";

    // Why a set must be loaded from the file on this machine, or null when Data Explorer already holds exactly that file.
    public static string? LoadNeeded(LongMemEvalLocalFile file, IReadOnlyList<(string Flavor, string Revision, int Questions)> stored, LongMemEvalFlavor flavor, long turns)
    {
        var rows = stored.Where(row => row.Flavor == flavor.Id).ToArray();
        if (rows.Length == 0)
            return $"no {flavor.Name} questions are loaded";
        if (rows.Length > 1)
            return $"{flavor.Name} holds {rows.Length} revisions at once";
        if (rows[0].Revision != file.Revision)
            return $"{flavor.Name} is loaded from revision {rows[0].Revision}, and the file here is {file.Revision}";
        if (rows[0].Questions != file.Questions)
            return $"{flavor.Name} holds {rows[0].Questions} questions, and the file here has {file.Questions}";
        return turns <= 0 ? "no turns are loaded" : null;
    }

    // ---- what the LongMemEval screen reads ----------------------------------------------------------------

    // "abstention" is a filter of its own because the benchmark marks it on the id rather than as a type.
    public const string AbstentionFilter = "abstention";

    public static string QuestionsQuery(string flavor, string? questionType, bool readyOnly = false)
        => $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor)}{ReadyFilter(flavor, readyOnly)}{TypeFilter(questionType)} " +
           "| order by QuestionType asc, QuestionId asc " + QuestionProjection;

    // No type is every question; the abstention filter is every abstention question, whatever its type.
    private static string TypeFilter(string? questionType) => questionType switch
    {
        null or "" => string.Empty,
        AbstentionFilter => " | where IsAbstention",
        _ => $" | where QuestionType == {KustoText.Quote(questionType)}"
    };

    // Only the questions stage_benchmark has made ready, so an evaluation asks what is staged and never stages its own:
    // eve-documentation/DECISIONS.md#decision-a-benchmark-is-staged-once-and-copied-on-demand
    private static string ReadyFilter(string flavor, bool readyOnly)
        => readyOnly ? $" | where QuestionId in ({EveTables.StagedBenchmarkTurns} | where Flavor == {KustoText.Quote(flavor)} | distinct QuestionId)" : string.Empty;

    // What ReadQuestions reads, the lists as text so they come back as one cell each.
    private const string QuestionProjection =
        "| project Flavor, QuestionId, QuestionType, IsAbstention, Question, Answer, QuestionDate, " +
        "SessionIds = tostring(SessionIds), SessionDates = tostring(SessionDates), SessionKeys = tostring(SessionKeys), " +
        "AnswerSessionIds = tostring(AnswerSessionIds), TurnCount, Revision";

    // Questions drawn at random by a random number per row, since Kusto's sample favours speed over an even draw; contested questions are
    // left out before the draw unless the evaluation includes them, so a draw still returns as many as asked.
    public static string RandomQuestionsQuery(string flavor, int count, string? questionType = null, bool includeContested = false, bool readyOnly = false)
        => (includeContested ? string.Empty : $"let contested = {ContestedQuestionsTable.ContestedIdsQuery()};\n") +
           $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor)}{ReadyFilter(flavor, readyOnly)}{TypeFilter(questionType)}{(includeContested ? string.Empty : " | where QuestionId !in (contested)")} " +
           $"| extend Draw = rand() | top {count.ToString(System.Globalization.CultureInfo.InvariantCulture)} by Draw asc | project-away Draw | order by QuestionId asc " + QuestionProjection;

    // Every question's id, type and abstention flag, all the question sets need to deal them.
    public static string QuestionKeysQuery(string flavor)
        => $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor)} | distinct QuestionId, QuestionType, IsAbstention";

    public static IReadOnlyList<LongMemEvalQuestionKey> ReadQuestionKeys(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new LongMemEvalQuestionKey(row.Text("QuestionId") ?? string.Empty, row.Text("QuestionType") ?? string.Empty, row.Flag("IsAbstention"))).ToArray();

    // The questions an evaluation names, read back by id from the set it chose them from.
    public static string QuestionsByIdQuery(string flavor, IEnumerable<string> questionIds, bool readyOnly = false)
        => $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavor)} " +
           $"and QuestionId in ({string.Join(", ", questionIds.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))}){ReadyFilter(flavor, readyOnly)} " + QuestionProjection;

    public static string TurnsQuery(IEnumerable<string> sessionKeys)
        => $"{EveTables.Conversations} | where SessionKey in ({string.Join(", ", sessionKeys.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))}) " +
           "| summarize arg_max(LoadedAt, *) by SessionKey, TurnIndex " +
           "| order by SessionKey asc, TurnIndex asc | project SessionKey, TurnIndex, Role, Content, HasAnswer";

    public static IReadOnlyList<LongMemEvalQuestion> ReadQuestions(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new LongMemEvalQuestion(
            row.Text("Flavor") ?? string.Empty,
            row.Text("QuestionId") ?? string.Empty,
            row.Text("QuestionType") ?? string.Empty,
            row.Flag("IsAbstention"),
            row.Text("Question") ?? string.Empty,
            row.Text("Answer") ?? string.Empty,
            row.Text("QuestionDate") ?? string.Empty,
            JsonTextArray(row.Raw("SessionIds")),
            JsonTextArray(row.Raw("SessionDates")),
            JsonTextArray(row.Raw("SessionKeys")),
            JsonTextArray(row.Raw("AnswerSessionIds")),
            row.Int("TurnCount"))).ToArray();

    public static IReadOnlyDictionary<string, IReadOnlyList<LongMemEvalTurn>> ReadTurns(IReadOnlyList<KustoRow> rows)
        => rows
            .GroupBy(row => row.Text("SessionKey") ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<LongMemEvalTurn>)group
                    .Select(row => new LongMemEvalTurn(row.Int("TurnIndex"), row.Text("Role") ?? string.Empty, row.Text("Content") ?? string.Empty, row.Flag("HasAnswer")))
                    .OrderBy(turn => turn.TurnIndex)
                    .ToArray(),
                StringComparer.Ordinal);

    private static IReadOnlyList<string> JsonTextArray(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().Select(ValueText).ToArray()
            : [];
    }

    // Some answers are numbers rather than text, so anything that is not a string is kept as the JSON it was written as.
    private static string ValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };

    private static string Timestamp(DateTimeOffset value)
        => "datetime(" + value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture) + ")";
}

// The words a benchmark question's type is shown in, kept beside the reads so a test can call them.
public static class LongMemEvalWords
{
    public static string TypeLabel(LongMemEvalQuestion question)
        => question.IsAbstention ? question.QuestionType + ", abstention" : question.QuestionType;
}
