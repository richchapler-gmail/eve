using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What each step of the Memory Rule Set comes to on an average turn, and how that number has moved, for the page's Statistics. Read from rows every turn already keeps.
// decision-overview-is-read-from-what-turns-keep
public static class TurnAverages
{
    public const string FunctionName = "get_turn_averages";

    // Drawn by month once this many are full, and by day until then. A month is full once this many of its days hold a number.
    public const int MonthsToDrawByMonth = 3, FullMonthDays = 10;
    private const int MostMonths = 12;

    // The names the answer uses, each a number a turn, a memory or a day has one of.
    public const string Prompts = "prompts";
    public const string KeptOfFound = "silverKept";
    public const string BronzeTurnedDown = "bronzeTurnedDown";
    // Of the turns Tin Node was asked on: the things it named, how many of them led to a node, and the percent it was too late for.
    public const string TinNamed = "tinNamed", TinLed = "tinLed", TinLate = "tinLate";
    public static readonly IReadOnlyList<string> Names = ["corrected", "split", "parse", TinNamed, TinLed, TinLate, "match", "matchGold", "matchSilver", "matchBronze", "pull", "closest", "scored", "passed", "kept", "missed", "memories", "instructions",
        Prompts, "confidence", "bronzeChunks", "silverChunks", KeptOfFound, BronzeTurnedDown, "goldChunks", "bronzeNodes", "silverNodes", "goldNodes", .. BoxTimes.Names.Select(TimeOf)];

    public static string TimeOf(string box) => box + "Ms";

    // What is counted of each prompt, by its tier, the name its steps are kept by and one of these: how many it made a turn, how long a call of it takes, and the percent of what it was given that it left
    // out and that it changed. A Gold Node prompt looks at many things and keeps a step a run, so its percents are of its runs.
    public const string PromptMade = "made", PromptLeftOut = "leftOut", PromptChanged = "changed";
    public static string OfPrompt(string tier, string key, string what) => $"{tier}|{key}|{what}";
    private static readonly IReadOnlyList<string> Makes = [PromptSteps.Added, PromptSteps.Written], LeavesOut = [PromptSteps.Refused, PromptSteps.Dropped, PromptSteps.NoThing], Changes = [PromptSteps.Rewritten, PromptSteps.Changed, PromptSteps.Joined];

    // Only for a question about days that are over; one that reaches into today is asked without it.
    public const string KeptADay = "set query_results_cache_max_age = time(1d);";

    // Whole days alone, through the last midnight where the person is, so the words stay the same till the next one and Data Explorer keeps the answer until then.
    public static string Query(string userId, DateTimeOffset now, string? timeZone)
    {
        string zone = DisplayTimeZoneSettings.Normalize(timeZone), user = KustoText.Quote(userId);
        var local = DisplayTimeZoneSettings.ResolveZone(zone)!;
        var today = TimeZoneInfo.ConvertTime(now, local).Date;
        DateTimeOffset At(DateTime day) => new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day, DateTimeKind.Unspecified), local), TimeSpan.Zero);
        string Within(string column) => $"{column} >= {KustoText.Time(At(new DateTime(today.Year, today.Month, 1).AddMonths(1 - MostMonths)))} and {column} < {KustoText.Time(At(today))}";
        string Numbers(string lines) => $"todynamic(strcat('[', strcat_array(extract_all(@'{lines}', PackedPrompt), ','), ']'))";
        IReadOnlyList<string> numbers =
        [
            // A pass that could not run says nothing of the words.
            "'corrected', iff(isempty(Spelling) or Spelling startswith 'not checked', real(null), iff(Spelling startswith 'no changes', 0.0, 100.0))",
            "'split', todouble(max_of(1, array_length(set_union(todynamic(strcat('[', strcat_array(extract_all(@'(?m)^\\s*Prompt Chunk (\\d+): ', PackedPrompt), ','), ']')), dynamic([])))))",
            "'parse', todouble(array_length(set_difference(set_union(split(Nouns, ' | '), split(Locations, ' | ')), dynamic(['']))))",
            $"'{TinNamed}', iff(Tin and isempty(Stood), todouble(array_length(set_difference(set_union(split(Nouns, ' | '), split(Locations, ' | ')), dynamic([''])))), real(null))",
            $"'{TinLed}', iff(Tin and isempty(Stood) and isnotempty(Matched), todouble(countof(Matched, '\"nodes\":[') - countof(Matched, '\"nodes\":[]')), real(null))",
            $"'{TinLate}', iff(Tin, iff(Stood has 'took longer than', 100.0, 0.0), real(null))",
            "'match', iff(isempty(Pulled), real(null), todouble(countof(Pulled, '\"count\":')))",
            .. new[] { ChunkTiers.Gold, ChunkTiers.Silver, ChunkTiers.Bronze }.Select(tier => $"'match{tier}', iff(isempty(Pulled), real(null), todouble(countof(Pulled, '\"tier\":\"{tier}\"')))"),
            "'pull', iff(isempty(Pulled), real(null), todouble(array_sum(todynamic(strcat('[', strcat_array(extract_all(@'\"count\":(\\d+)', Pulled), ','), ']')))))",
            "'closest', todouble(series_stats_dynamic(Scored).max)", "'scored', todouble(series_stats_dynamic(Scored).avg)", "'passed', todouble(series_stats_dynamic(Passed).avg)",
            "'kept', todouble(array_length(Passed))", "'missed', todouble(array_length(Missed))", "'memories', todouble(array_length(Passed) + Conversations)",
            "'instructions', iff(isempty(Instructions), 0.0, todouble(array_length(split(Instructions, ' | '))))",
            .. BoxTimes.Steps.Select(step => $"'{TimeOf(step.Name)}', todouble({BoxTimes.StepMilliseconds(step.Step)})"),
        ];
        // A turn's rows in one of the tables of what was made, however many turns a row names.
        string Made(string table, string made, string id, string name, string which)
            => $"  ({table} | where {Within(made)} and UserId == {user} and {which} | mv-expand Turn = TranscriptIds to typeof(string) | summarize At = min({made}), Value = todouble(count_distinctif({id}, {id} !startswith '{ChunkRechunking.ReadThroughPrefix}')) by Turn | project At, Name = '{name}', Value)";
        static string In(IReadOnlyList<string> outcomes) => $"in ({string.Join(", ", outcomes.Select(KustoText.Quote))})";
        return string.Join("\n",
        [
            KeptADay,
            $"let Turns = materialize({EveTables.Transcripts} | where {Within("Timestamp")} and {TranscriptUser.Is(user)} | summarize At = min(Timestamp), Kept = min(ingestion_time()), Prompted = max(iff(isnotempty(Prompt), 1, 0)), Words = take_anyif({BoxTimes.AsHash("Prompt")}, isnotempty(Prompt)), Confidence = max(todouble(Payload.Confidence)) by TranscriptId);",
            $"let Packed = {EveTables.PackedPrompts} | where {Within("Created")} and UserId == {user} and PackedPrompt has 'query chunks'",
            $"  | extend Spelling = extract(@'• {PromptCorrection.CorrectedLabel}: ?(.*)', 1, PackedPrompt), Nouns = trim(' ', extract(@'• nouns: ?(.*)', 1, PackedPrompt)), Locations = trim(' ', extract(@'• locations: ?(.*)', 1, PackedPrompt)),",
            $"      Tin = PackedPrompt matches regex @'• {BoxTimes.NameThingsStep}: \\d+ ms', Stood = extract(@\"• {TinNaming.StoodLabel}: ?(.*)\", 1, PackedPrompt), Matched = tostring(todynamic(extract(@'• {RecallPath.Label}: ?(.*)', 1, PackedPrompt)).words),",
            $"      Pulled = tostring(todynamic(extract(@'• {RecallPath.Label}: ?(.*)', 1, PackedPrompt)).pulled), Instructions = extract(@'(?m)^\\s*{PackedInstructions.Label}(.*)', 1, PackedPrompt),",
            $"      Passed = {Numbers(@"(?m)^\s*Memory \d+, a saved (?:statement|fact): score ([0-9.]+), from")}, Missed = {Numbers(@"(?m)^\s*([0-9.]+), a saved (?:statement|fact)[^\n]*; (?:words|meaning) ")},",
            "      Conversations = countof(PackedPrompt, @'(?m)^\\s*Memory \\d+, a past conversation[^:\\n]*: score ', 'regex')",
            "  | extend Scored = array_concat(Passed, Missed)",
            $"  | project At = Created, Each = bag_pack({string.Join(", ", numbers)})",
            "  | mv-expand Each | extend Name = tostring(bag_keys(Each)[0]) | project At, Name, Value = todouble(Each[Name]);",
            // Each step once, however often the hub delivered it, and none of the words it holds.
            $"let Steps = materialize({EveTables.PromptSteps} | where {Within("Made")} and UserId == {user} | project Made, Tier, Step, Prompt, Outcome, AskedAt, Milliseconds, Words",
            "  | summarize take_any(Prompt, Outcome, AskedAt, Milliseconds, Words) by Made, Tier, Step | extend Named = strcat(Tier, '|', Prompt, '|'));",
            $"let Readings = materialize({TurnedDownLines.ReadingsOf(userId)});",
            "union",
            "  Packed,",
            $"  (Turns | where Prompted == 1 | summarize Value = todouble(count()) by At = startofday(datetime_utc_to_local(At, {KustoText.Quote(zone)})) | project At = datetime_local_to_utc(At, {KustoText.Quote(zone)}), Name = '{Prompts}', Value),",
            "  (Turns | project At, Name = 'confidence', Value = Confidence),",
            $"  ({EveTables.Chunks} | where {Within("Created")} and UserId == {user} | summarize At = min(Created), Value = todouble(count()) by TranscriptId | project At, Name = 'bronzeChunks', Value),",
            $"  ({BoxTimes.AnswersQuery("Turns", $"{EveTables.PackedPrompts} | where {Within("Created")} and UserId == {user}")} | extend Name = '{TimeOf(BoxTimes.Response)}'),",
            // The dictionaries' nodes are made as a turn lands, until a prompt first made them.
            $"  ({EveTables.TranscriptEntities} | where {Within("Created")} and Author == '{TranscriptLanes.EveAuthor}' | project TranscriptId, Written = ingestion_time() | join kind=inner (Turns | project TranscriptId, At, Kept) on TranscriptId | where Written < Kept + 10m",
            $"    | summarize Value = max_of(0.0, (max(Written) - min(Kept)) / 1ms) by TranscriptId, At | where At < coalesce(toscalar(Steps | where Tier == '{PromptTable.BronzeNode.Name}' | summarize min(Made)), datetime(9999-12-31)) | project At, Name = '{TimeOf(BoxTimes.BronzeNode)}', Value),",
            $"  ({BoxTimes.WorkQuery("Steps")}),",
            // A turn's own mark is a row with no words, so a turn that left nothing worth remembering counts as none.
            Made(EveTables.SilverChunks, "Rechunked", "SilverId", "silverChunks", $"isnotempty(SilverId) and isempty(Subject) and (isnotempty(Chunk) or SilverId startswith '{SilverMaking.MarkIdOf(string.Empty)}')") + ",",
            Made(EveTables.GoldChunks, "Distilled", "GoldId", "goldChunks", "isnotempty(GoldId)") + ",",
            Made(EveTables.SilverNodes, "Made", "SilverNodeId", "silverNodes", "isnotempty(SilverNodeId)") + ",",
            Made(EveTables.GoldNodes, "Made", "GoldNodeId", "goldNodes", "isnotempty(GoldNodeId)") + ",",
            $"  ({EveTables.TranscriptEntities} | where {Within("Created")} | join kind=inner (Turns | project TranscriptId, At) on TranscriptId | summarize At = min(At), Value = todouble(count_distinct(tolower(Entity))) by TranscriptId | project At, Name = 'bronzeNodes', Value),",
            // Each memory a turn's prompts found, by where the last of them left it.
            $"  ({EveTables.PromptSteps} | where {Within("Made")} and UserId == {user} and Tier == '{PromptTable.SilverChunk.Name}' and isnotempty(MemoryId) | summarize arg_max(Step, After, Outcome) by Made, MemoryId",
            $"    | project At = Made, Name = '{KeptOfFound}', Value = iff(isnotempty(After) and Outcome != '{PromptSteps.Refused}', 100.0, 0.0)),",
            // Each Bronze line and whether Silver turned it down, from the first one that was: a turn's Silver is made minutes after its Bronze, and nothing older was written down.
            $"  ({EveTables.Chunks} | where {Within("Created")} and UserId == {user} and Author in ('{TranscriptLanes.UserSummaryAuthor}', '{TranscriptLanes.EveSummaryAuthor}') and isnotempty(Chunk) and Created >= toscalar(Readings | summarize min(Rechunked)) - 10m",
            "    | summarize At = min(Created) by Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)) | join kind=leftouter (Readings | where Down | distinct Key, Down) on Key",
            $"    | project At, Name = '{BronzeTurnedDown}', Value = iff(Down == true, 100.0, 0.0)),",
            // One answer leaves many steps and took its time once.
            $"  (Steps | where isnotnull(Milliseconds) | summarize Value = todouble(take_any(Milliseconds)) by Named, AskedAt | project At = AskedAt, Name = strcat(Named, '{TimeOf(string.Empty)}'), Value),",
            $"  (Steps | summarize Value = todouble(countif(Outcome {In(Makes)})) by Named, Made | project At = Made, Name = strcat(Named, '{PromptMade}'), Value),",
            $"  (Steps | where Outcome !in ('{PromptSteps.FoundNothing}', '{PromptSteps.Unread}') | mv-expand Word = iff(Tier != '{PromptTable.GoldNode.Name}' and array_length(Words) > 0, Words, dynamic([{{}}]))",
            "    | extend Did = iff(isempty(Word.Outcome), Outcome, tostring(Word.Outcome))",
            $"    | mv-expand What = dynamic(['{PromptLeftOut}', '{PromptChanged}']) to typeof(string)",
            $"    | project At = Made, Name = strcat(Named, What), Value = iff(Did {In(LeavesOut)} and What == '{PromptLeftOut}' or Did {In(Changes)} and What == '{PromptChanged}', 100.0, 0.0))",
            "| where isfinite(Value)",
            $"| summarize Total = sum(Value), Count = count() by Name, Day = startofday(datetime_utc_to_local(At, {KustoText.Quote(zone)}))",
        ]);
    }

    // Each name's average over all of it from the first full month on, since one stray turn in a month long before is no usual day, and the same for each day or month between the first and the last with a number, null where that one has none.
    public static JsonObject Of(IReadOnlyList<KustoRow> rows)
    {
        var read = rows.Select(row => (Name: row.Text("Name") ?? string.Empty, Day: row.Time("Day")?.UtcDateTime.Date, Total: row.Number("Total"), Count: row.Number("Count")))
            .Where(row => row is { Day: not null, Total: not null, Count: > 0 }).Select(row => (row.Name, Day: row.Day!.Value, Total: row.Total!.Value, Count: row.Count!.Value)).ToList();
        if (read.Count == 0)
            return new JsonObject { ["by"] = "day", ["days"] = new JsonArray(), ["averages"] = new JsonObject() };
        static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);
        var full = read.GroupBy(row => MonthOf(row.Day)).Where(month => month.Select(row => row.Day).Distinct().Count() >= FullMonthDays).Select(month => month.Key).Order().ToList();
        if (full.Count > 0)
            read.RemoveAll(row => row.Day < full[0]);
        bool byMonth = full.Count >= MonthsToDrawByMonth;
        DateTime When(DateTime day) => byMonth ? MonthOf(day) : day;
        var days = new List<DateTime>();
        for (var at = When(read.Min(row => row.Day)); at <= read.Max(row => row.Day); at = byMonth ? at.AddMonths(1) : at.AddDays(1))
            days.Add(at);
        static double Average(IEnumerable<(string Name, DateTime Day, double Total, double Count)> some) => Math.Round(some.Sum(row => row.Total) / some.Sum(row => row.Count), 3);
        return new JsonObject
        {
            ["by"] = byMonth ? "month" : "day",
            ["days"] = new JsonArray(days.Select(day => (JsonNode?)day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray()),
            ["averages"] = new JsonObject(read.GroupBy(row => row.Name, StringComparer.Ordinal).OrderBy(name => name.Key, StringComparer.Ordinal).Select(name =>
            {
                var each = name.ToLookup(row => When(row.Day));
                return new KeyValuePair<string, JsonNode?>(name.Key, new JsonObject
                {
                    ["average"] = Average(name),
                    ["line"] = new JsonArray(days.Select(day => each.Contains(day) ? (JsonNode?)Average(each[day]) : null).ToArray()),
                });
            })),
        };
    }
}
