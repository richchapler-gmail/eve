using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Deploy;

// A made-up person in each test copy's database with twice the memories of the person who has most, so a search that breaks only once there is much to
// search breaks on the copy and not on the live eve. decision-a-try-searches-twice-as-much-memory-as-anyone-has
public sealed class DeployPretendMemories : IDeployStep
{
    public const string StepId = "data-explorer-pretend-memories";

    // A trial's made-up people are left out of learning and of the users listed, so this one is named as they are; its number is raised when its rows change shape.
    public const string UserId = TrialRequests.TrialIdPrefix + "pretend-memories-1";

    // Twice what the owner had on December 24, 2026. The live eve's own deploy says when somebody passes one of them.
    public const int Bronze = 90_000;
    public const int Turns = 7_200;
    public const int Silver = 9_000;
    public const int Gold = 700;
    public const int Quarantined = 3_800;
    public const int Words = 17_500;
    private const int EntitiesPerTurn = 40;
    private const int ChunksPerTurn = 13;
    private const int Subjects = 1_500;
    private const string TurnPrefix = "pretend-";
    private const string EntityAuthor = "Pretend";

    // Words nobody has said and no lexicon holds, so the vectors made up for them stand in for no real word's.
    private static readonly string[] Syllables = ["za", "ke", "ro", "bi", "lu", "mo", "ta", "ne", "vi", "du", "pa", "se", "ko", "gi", "fu", "ra", "le", "so", "ti", "nu"];
    private const string Ending = "quorm";

    // Any one word is said in many turns, never beside the same others: a prime shares no factor with the count of words.
    private const int Stride = 7919;

    public static string Word(int number)
        => string.Concat(new[] { 1, 20, 400, 8000 }.Select(place => Syllables[number / place % Syllables.Length])) + Ending;

    private static string WordKql(string number)
        => $"strcat({string.Join(", ", new[] { 1, 20, 400, 8000 }.Select(place => $"tostring(Syllables[toint(({number}) / {place} % {Syllables.Length})])"))}, \"{Ending}\")";

    private static string EntityKql(string turn, string place) => WordKql($"(({turn}) * {EntitiesPerTurn} + {place}) * {Stride} % {Words}");

    private static string SubjectKql(string number) => WordKql($"(({number}) * {Stride}) % {Words}");

    // A name said in turns, chunks, Silver and Gold alike, so every part of the search has rows to read; one alone, since a memory holding one name of two
    // scores half and is passed over for one that is only near.
    public static readonly string Asked = Word(Stride % Words) is var word ? char.ToUpperInvariant(word[0]) + word[1..] : string.Empty;
    public static string Question { get; } = $"What do you know about {Asked}?";

    // One table's made-up rows: how many it should hold, how to count those it holds, and the rows from one number up to another. Made in order and each
    // batch whole or not at all, so the count says where to go on from.
    public sealed record Part(string Table, int Rows, int RowsAtOnce, string Held, Func<int, int, string> Made);

    private static readonly string Mine = $"where UserId == {KustoText.Quote(UserId)}";

    public static IReadOnlyList<Part> Parts { get; } =
    [
        new(EveTables.EntityVectors, Words + 1, 6_000, $"where Entity endswith_cs \"{Ending}\" or Entity == {KustoText.Quote(Question)}", (from, to) => Vectors + Rows(from, to,
            $"extend Entity = iff(I == {Words}, {KustoText.Quote(Question)}, {WordKql("I")}), Level = iff(I == {Words}, {MostLeaning}, 0), Own = iff(I == {Words}, 0, 1)",
            Embedded,
            $"project Entity, Embedding, Created = datetime({FirstDay})")),
        new(EveTables.Chunks, Bronze, 9_000, Mine, (from, to) => Vectors + Rows(from, to,
            $"extend Turn = I / {ChunksPerTurn}, Place = I % {ChunksPerTurn}, Level = hash(I, {MostLeaning + 1}), Own = 1",
            Embedded,
            $"project TranscriptId = {TurnKql("Turn")}, UserId = {KustoText.Quote(UserId)}, Author = {AuthorKql("Place")}, Position = toint(Place / 2 + 1), "
                + $"Chunk = strcat(\"The \", {EntityKql("Turn", "Place * 2")}, \" is kept beside the \", {EntityKql("Turn", "Place * 2 + 1")}, \", note \", I, \".\"), Embedding, "
                + $"Created = {DayKql("Turn")}, Kind = \"{ChunkKinds.Fact}\"")),
        new(EveTables.Transcripts, Turns, 1_200, Mine, (from, to) => Said + Rows(from, to,
            // One long word stands in for the length of an answer, since every word of it would be parsed and add nothing to the search.
            $"project TranscriptId = {TurnKql("I")}, Timestamp = {DayKql("I")}, ConversationId = strcat(\"{TurnPrefix}talk-\", I / 20), ExchangeId = {TurnKql("I")}, Role = \"{TranscriptRoles.Exchange}\", "
                + $"Prompt = strcat(\"what about the \", {EntityKql("I", "0")}), PromptEmbedding = dynamic(null), PackedPrompt = \"\", "
                + $"Response = strcat(\"It is kept beside the \", {EntityKql("I", "1")}, \". \", strcat_array(repeat(hash_md5(I), 45), \"\")), ResponseEmbedding = dynamic(null), "
                + $"PackerVersion = \"\", Payload = bag_pack(\"UserId\", {KustoText.Quote(UserId)}, \"Channel\", \"{CostChannels.Automated}\", \"Confidence\", 100), "
                + $"UserId = {KustoText.Quote(UserId)}, PreviousTurnId = iff(I % 20 == 0, \"\", {TurnKql("I - 1")}), Answered = true")),
        new(EveTables.TranscriptEntities, Turns * EntitiesPerTurn, 100_000, $"where Author == \"{EntityAuthor}\"", (from, to) => Said + Rows(from, to,
            $"extend Turn = I / {EntitiesPerTurn}, Place = I % {EntitiesPerTurn}",
            $"project TranscriptId = {TurnKql("Turn")}, Author = \"{EntityAuthor}\", Entity = {EntityKql("Turn", "Place")}, Kind = \"{TranscriptEntities.NounKind}\", Created = {DayKql("Turn")}")),
        // One Silver row in twenty is a mend, which alone carries a vector; the last row marks how far Re-Chunk has read, so no chunk waits for it.
        new(EveTables.SilverChunks, Silver + 1, 9_001, Mine, (from, to) => Vectors + Rows(from, to,
            $"extend Turn = I * {ChunksPerTurn} % {Turns}, Level = hash(I, {MostLeaning + 1}), Own = 1, Mark = I == {Silver}",
            Embedded,
            $"project UserId = {KustoText.Quote(UserId)}, Chunk = iff(Mark, \"\", strcat(\"The \", {SubjectKql($"I % {Subjects}")}, \" is kept beside the \", {EntityKql("Turn", "1")}, \".\")), "
                + $"Kind = iff(Mark, \"\", \"{ChunkKinds.Fact}\"), Embedding = iff(I % 20 == 0 and not(Mark), Embedding, dynamic(null)), Count = 2, FirstSaid = {DayKql("Turn")}, LastSaid = {DayKql("Turn")}, "
                + $"TranscriptIds = iff(Mark, dynamic([]), pack_array({TurnKql("Turn")})), Folded = datetime(null), SilverId = iff(Mark, \"{ChunkRechunking.ReadThroughId}\", strcat(\"{TurnPrefix}silver-\", I)), "
                + $"Subject = iff(Mark, \"\", {SubjectKql($"I % {Subjects}")}), Lasting = true, BronzeKeys = iff(Mark, dynamic([]), pack_array({KeyKql("Turn", "0")}, {KeyKql("Turn", "2")})), "
                + $"ValidFrom = iff(Mark, {DayKql($"{Turns}")}, {DayKql("Turn")}), ValidTo = datetime(null), IsCurrent = not(Mark), Model = \"\", Rechunked = {DayKql($"{Turns}")}")),
        new(EveTables.SilverQuarantine, Quarantined, Quarantined, Mine, (from, to) => Said + Rows(from, to,
            $"extend Turn = I % {Turns}",
            $"project UserId = {KustoText.Quote(UserId)}, Subject = \"\", Chunk = strcat(\"The \", {EntityKql("Turn", "8")}, \" was misread, note \", I, \".\"), BronzeKeys = pack_array({KeyKql("Turn", "4")}), "
                + $"TranscriptIds = pack_array({TurnKql("Turn")}), Reason = {KustoText.Quote(ChunkRechunking.Misread)}, Rechunked = {DayKql($"{Turns}")}")),
        new(EveTables.GoldChunks, Gold, Gold, Mine, (from, to) => Said + Rows(from, to,
            $"extend Turn = I * {ChunksPerTurn} % {Turns}",
            $"project UserId = {KustoText.Quote(UserId)}, Subject = {SubjectKql($"I % {Subjects / 5}")}, Chunk = strcat(\"The \", {SubjectKql($"I % {Subjects / 5}")}, \" is kept, fact \", I, \".\"), Kind = \"{ChunkKinds.Fact}\", "
                + $"Count = 2, FirstSaid = {DayKql("Turn")}, LastSaid = {DayKql("Turn")}, TranscriptIds = pack_array({TurnKql("Turn")}, {TurnKql($"(Turn + 1) % {Turns}")}), "
                + $"ChunkKeys = pack_array({KeyKql("Turn", "0")}, {KeyKql($"(Turn + 1) % {Turns}", "0")}), Model = \"\", Distilled = {DayKql($"{Turns}")}"))
    ];

    private const string FirstDay = "2026-01-01";

    private static string DayKql(string turn) => $"(datetime({FirstDay}) + ({turn}) * 1h)";

    private static string TurnKql(string turn) => $"strcat(\"{TurnPrefix}\", {turn})";

    private static string AuthorKql(string place) => $"iff({place} % 2 == 0, \"{TranscriptLanes.UserSummaryAuthor}\", \"{TranscriptLanes.EveSummaryAuthor}\")";

    private static string KeyKql(string turn, string place) => $"strcat(\"{TurnPrefix}\", {turn}, \"|{TranscriptLanes.UserSummaryAuthor}|\", {place} / 2 + 1)";

    private static readonly string Said = $"let Syllables = dynamic([{string.Join(",", Syllables.Select(syllable => $"\"{syllable}\""))}]);\n";

    // Every vector is two of 128 made-up ones added, leaning toward the question's by its Level, so chunks lie anywhere from far from the question to near it.
    // Hashed and not random, so a batch made on another day agrees with the ones before it.
    private const int MostLeaning = 20;
    private const int Bases = 128;
    private static readonly string Vectors = Said + string.Join("\n",
        $"let Bases = materialize(range Base from 0 to {Bases} step 1 | mv-expand Place = range(0, {EmbeddingSize.Dimensions - 1}) to typeof(long)",
        $"| extend Number = hash(Base * {EmbeddingSize.Dimensions} + Place, 2001) - 1000 | order by Base asc, Place asc | summarize Numbers = make_list(Number) by Base);",
        $"let Levels = materialize(Bases | where Base == {Bases} | mv-expand with_itemindex=Place Number = Numbers to typeof(long)",
        $"| mv-expand Level = range(0, {MostLeaning}) to typeof(long) | order by Level asc, Place asc | summarize Leaning = make_list(Number * Level / {MostLeaning}) by Level);\n");

    private static readonly string Embedded = string.Join("\n| ",
        $"extend Level = tolong(Level), First = iff(Own == 1, hash(I, {Bases}), long(-1)), Second = iff(Own == 1, hash(I + 1000003, {Bases}), long(-1))",
        "lookup kind=leftouter (Bases | project First = Base, FirstNumbers = Numbers) on First",
        "lookup kind=leftouter (Bases | project Second = Base, SecondNumbers = Numbers) on Second",
        "lookup kind=leftouter Levels on Level",
        "extend Embedding = iff(Own == 1, series_add(series_add(FirstNumbers, SecondNumbers), Leaning), Leaning)");

    private static string Rows(int from, int to, params string?[] steps) => $"range I from {from} to {to - 1} step 1\n| {string.Join("\n| ", steps)}";

    public static string CountQuery(Part part) => $"{part.Table} | {part.Held} | count";

    // Each batch still to make, from where the rows held leave off.
    public static IReadOnlyList<string> Appends(Part part, long held)
        => Enumerable.Range(0, (part.Rows + part.RowsAtOnce - 1) / part.RowsAtOnce)
            .Select(batch => (From: (int)Math.Max(held, batch * part.RowsAtOnce), To: Math.Min(part.Rows, (batch + 1) * part.RowsAtOnce)))
            .Where(batch => batch.From < batch.To)
            .Select(batch => $".set-or-append {part.Table} <|\n{part.Made(batch.From, batch.To)}").ToList();

    // The most any one real person holds of each thing, counted and never read, on the live eve alone.
    public static string MostHeldQuery { get; } = "union "
        + string.Join(", ", new[] { EveTables.Chunks, EveTables.Transcripts, EveTables.SilverChunks, EveTables.GoldChunks }
            .Select(table => $"({table} | where not(UserId startswith {KustoText.Quote(TrialRequests.TrialIdPrefix)}) | summarize Held = count() by UserId | summarize Held = max(Held) | project Table = \"{table}\", Held)"));

    // Which of them somebody now holds more of than the made-up person, so a try no longer searches as much as the live eve does.
    public static IReadOnlyList<string> Outgrown(IReadOnlyList<KustoRow> held)
        => held.Select(row => (Table: row.Text("Table") ?? string.Empty, Held: long.TryParse(row.Text("Held"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long rows) ? rows : 0))
            .Where(row => Parts.FirstOrDefault(part => part.Table == row.Table) is { } part && row.Held > part.Rows)
            .Select(row => $"{row.Table} {row.Held.ToString(CultureInfo.InvariantCulture)} of {Parts.First(part => part.Table == row.Table).Rows.ToString(CultureInfo.InvariantCulture)}").ToList();

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployPretendMemories(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => UserId;

    private async Task<DataExplorerClient?> OpenAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        return await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is { } located
            ? new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log)
            : null;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (!context.SharesParents)
                return DeployStepPresence.Exists("only a test copy holds made-up memories");
            if (await OpenAsync(context, DeployProbe.SilentLog, cancellationToken) is not { } kusto)
                return DeployStepPresence.Missing(UserId);

            var missing = new List<string>();
            foreach (var part in Parts)
            {
                long held = DataExplorerTables.ReadCount(await kusto.QueryAsync(CountQuery(part), cancellationToken));
                if (held < part.Rows)
                    missing.Add($"{part.Table} {held} of {part.Rows}");
            }
            return missing.Count == 0 ? DeployStepPresence.Exists($"{UserId} holds {Bronze} Bronze") : DeployStepPresence.Differs(string.Join(", ", missing));
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        try
        {
            var kusto = await OpenAsync(context, log, cancellationToken)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            if (!context.SharesParents)
            {
                var outgrown = Outgrown(KustoTable.Read(await kusto.QueryAsync(MostHeldQuery, cancellationToken)));
                return DeployStepResult.Skipped(outgrown.Count == 0
                    ? "Only a test copy holds made-up memories, and nobody has more than its person does"
                    : $"Only a test copy holds made-up memories, and somebody now has more than its person does, so raise it: {string.Join(", ", outgrown)}");
            }

            int made = 0;
            foreach (var part in Parts)
            {
                // A count that cannot be read is never taken for none, or every row would be made a second time.
                long held = DataExplorerTables.ReadCount(await kusto.QueryAsync(CountQuery(part), cancellationToken));
                if (held < 0)
                    throw new InvalidOperationException($"{part.Table} could not be counted");
                foreach (string append in Appends(part, held))
                    await kusto.ExecuteAsync($"making up {part.Table} for {UserId}", append, cancellationToken);
                made += (int)Math.Max(0, part.Rows - held);
            }
            // SCRATCH, never merged: what the rows weigh, and a runaway query once the limit is read back from the cluster.
            foreach (var part in Parts)
                log.Detail($"SCRATCH size {part.Table}: {DataExplorerTables.ReadCell(await kusto.ShowAsync($".show table {part.Table} extents | summarize Cell = strcat(round(sum(ExtentSize) / 1048576.0, 1), ' MB of ', sum(RowCount))", cancellationToken), "Cell")}");
            log.Detail("SCRATCH near: " + DataExplorerTables.ReadCell(await kusto.QueryAsync($"let Q = toscalar(EntityVectors | where Entity == {KustoText.Quote(Question)} | take 1 | project Embedding); Chunks | where UserId == '{UserId}' | extend S = series_cosine_similarity(Embedding, Q) | summarize Cell = strcat('least ', round(min(S), 2), ' mean ', round(avg(S), 2), ' most ', round(max(S), 2), ' near ', countif(S >= 0.45), ' numbers ', max(array_length(Embedding)), ' sample ', take_any(Chunk))", cancellationToken), "Cell"));
            var limit = DeployTestCopyLimits.Judge(await kusto.TryShowAsync($".show workload_group ['{DeployTestCopyLimits.WorkloadGroup}']", cancellationToken),
                await kusto.TryShowAsync(".show cluster policy request_classification", cancellationToken), DeployTestCopyLimits.Databases(context));
            log.Detail($"SCRATCH limit: {limit.State} {limit.Detail}");
            if (limit.State == DeployStepPresenceState.Exists)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                log.Detail($"SCRATCH runaway sent {DateTimeOffset.UtcNow:o}");
                try
                {
                    string answer = await kusto.QueryAsync("range x from 1 to 50000000 step 1 | extend y = tostring(new_guid()) | summarize Times = count() by y | summarize max(Times)", cancellationToken);
                    log.Detail($"SCRATCH runaway NOT stopped after {watch.Elapsed.TotalSeconds:0.0}s: {answer[..Math.Min(600, answer.Length)]}");
                }
                catch (Exception ex) { log.Detail($"SCRATCH runaway stopped after {watch.Elapsed.TotalSeconds:0.0}s: {ex.Message.ReplaceLineEndings(" ")[..Math.Min(700, ex.Message.Length)]}"); }
                await Task.Delay(TimeSpan.FromSeconds(20), cancellationToken);
                log.Detail("SCRATCH group: " + string.Join(" / ", KustoTable.Read(await kusto.ShowAsync(".show commands-and-queries | where StartedOn > ago(10m) and Text has 'new_guid' | project Cell = strcat(WorkloadGroup, ' ', State, ' ', MemoryPeak / 1048576, ' MB ', Duration, ' ', FailureReason)", cancellationToken)).Select(row => row.Text("Cell"))));
            }
            return DeployStepResult.Ok(made == 0 ? $"{UserId} already holds {Bronze} Bronze" : $"{UserId} given {made} rows, {Bronze} Bronze in all",
                new Dictionary<string, string> { ["Name"] = UserId });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{UserId} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
