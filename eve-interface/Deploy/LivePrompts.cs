using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Deploy;

// Whether the prompts real people sent kept their memory, read from Logs as main's deploy ends. The question a deploy asks holds no noun, so it runs the
// short search and passed twice on December 24, 2026 while the long one failed for everyone. decision-a-deploy-reads-whether-real-prompts-kept-their-memory
public static class LivePrompts
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    // One may be a passing fault of Data Explorer's; a second is the search itself.
    public const int FailsAt = 2;

    // One deploy of main as GitHub lists it; Started is its newest attempt's.
    public sealed record MainDeploy(long Id, string Commit, string? Conclusion, DateTimeOffset Started, DateTimeOffset Ended);

    public static IReadOnlyList<MainDeploy> ReadDeploys(string json)
    {
        try
        {
            return (JsonNode.Parse(json)?["workflow_runs"] as JsonArray ?? []).OfType<JsonObject>().Select(run => new MainDeploy(
                run["id"]!.GetValue<long>(), run["head_sha"]!.ToString(), run["conclusion"]?.ToString(), run["run_started_at"]!.GetValue<DateTimeOffset>(), run["updated_at"]!.GetValue<DateTimeOffset>())).ToList();
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    // Half an hour back, but never past a cure, a deploy of another commit straight after one that failed: the failures before it are what it mends, and
    // counting them would keep every cure from going live. A rerun of the same commit mends nothing, so it still counts them. Deploys are newest first.
    public static DateTimeOffset Since(IReadOnlyList<MainDeploy> deploys, long current, DateTimeOffset now)
    {
        var ended = deploys.SkipWhile(deploy => deploy.Id != current).Where(deploy => deploy.Id == current || deploy.Conclusion is "success" or "failure" or "timed_out").ToList();
        for (int at = 0; at < ended.Count; at++)
        {
            var before = ended.Skip(at + 1).FirstOrDefault(deploy => deploy.Commit != ended[at].Commit);
            if (before is null || before.Conclusion == "success" || (at > 0 && ended[at].Conclusion != "success"))
                continue;
            var cured = at == 0 ? ended[at].Started : ended[at].Ended;
            return cured > now - Window ? cured : now - Window;
        }
        return now - Window;
    }

    // Every prompt packed since then, newest first, an empty one left out since it has nothing to pack.
    public static string Query(DateTimeOffset since)
        => string.Join("\n",
            $"{EveTables.Logs}",
            $"| where Timestamp > {KustoText.Time(since)} and Message startswith {KustoText.Quote(ErrorTriage.PackedPromptRow)} and Message !endswith {KustoText.Quote(ErrorTriage.NothingToPack)}",
            "| project Timestamp, Level, Message",
            "| order by Timestamp desc",
            $"| take {ErrorTriage.MostRows}");

    public static (bool Passed, bool Warned, string Detail) Judge(IReadOnlyList<KustoRow> packed, DateTimeOffset since)
    {
        string from = since.UtcDateTime.ToString("HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var failed = packed.Where(row => string.Equals(row.Text("Level"), "WARN", StringComparison.OrdinalIgnoreCase)).ToList();
        if (failed.Count == 0)
            return (true, false, packed.Count == 0 ? $"no prompt was packed since {from}, so none could lose its memory" : $"all {packed.Count} prompts packed since {from} kept their memory");
        var last = failed[0];
        return (failed.Count < FailsAt, true, $"{failed.Count} of {packed.Count} prompts packed since {from} failed to bring back memory, the last at "
            + $"{last.Time("Timestamp")?.UtcDateTime.ToString("HH:mm:ss'Z'", CultureInfo.InvariantCulture)}: {PackedMemories.OneLine(last.Text("Message") ?? string.Empty)}");
    }
}
