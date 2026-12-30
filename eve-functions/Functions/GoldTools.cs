using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// One Silver memory at a time married with the Silver and Gold that say the same, by whichever Gold Chunk prompts the Prompts table has in use, in their order.
// This finds what is close and carries the Gold from one prompt to the next; it names no prompt and keeps nothing.
public sealed class GoldTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly SilverTools.Ask _ask;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;

    public GoldTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, SilverTools.Ask ask, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts)
    {
        _query = query;
        _ask = ask;
        _prompts = prompts;
    }

    private static JsonObject Said(string message) => new() { ["message"] = message };

    // MCP tool: the Gold the prompts in use would make of up to five Silver memories, each looked back from by itself. Nothing is written.
    public async Task<JsonNode?> MakeByHandAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) is not { Length: > 0 } userId)
            return Said("No person was named, so no Gold is made.");
        var named = OperationalAnswer.Strings(body, GoldMaking.SilverField).Distinct(StringComparer.Ordinal).ToList();
        if (named.Count > GoldMaking.MostByHand)
            return Said($"Name at most {GoldMaking.MostByHand} Silver memories by id, or none for the newest; nothing was read.");
        string asked = (JsonKinds.StringOrNull(body[GoldMaking.SizeField]) ?? string.Empty).Trim();
        string? size = new[] { ModelSizes.Small, ModelSizes.Medium }.FirstOrDefault(each => string.Equals(each, asked, StringComparison.OrdinalIgnoreCase));
        if (asked.Length > 0 && size is null)
            return Said($"{GoldMaking.SizeField} is {ModelSizes.Small} or {ModelSizes.Medium}; nothing was read.");

        var inForce = _prompts(cancellationToken);
        var names = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        var fresh = GoldMaking.Read(await _query(GoldMaking.NewQuery(userId, named), cancellationToken).ConfigureAwait(false), 1);
        string person = (await names.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
        var prompts = PromptTable.InUse(PromptTable.GoldChunk, await inForce.ConfigureAwait(false));
        if (prompts.Count == 0)
            return Said(PromptTable.NoneInUse(PromptTable.GoldChunk));
        if (fresh.Count == 0)
            return Said(named.Count == 0 ? "They have no Silver yet, so there is nothing to marry." : "No Silver of theirs now has any of these ids.");
        var sent = prompts.Select(prompt => prompt.For(person) with { Job = size is null ? prompt.Job : JobModels.AtSize(size) }).ToList();

        var told = new JsonArray();
        var married = new HashSet<string>(StringComparer.Ordinal);
        int made = 0;
        foreach (var memory in fresh)
        {
            // The one a new memory was just married with has its Gold; asking again from its side would make the same one twice.
            if (married.Contains(memory.Id))
            {
                told.Add((JsonNode)new JsonObject { ["memory"] = memory.Memory, ["message"] = "Married just above." });
                continue;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            JsonObject one;
            try
            {
                var near = GoldMaking.Read(await _query(GoldMaking.NearQuery(userId, memory.Id), cancellationToken).ConfigureAwait(false), 2);
                IReadOnlyList<GoldMaking.Source> sources = [memory with { Label = "M1" }, .. near];
                var (steps, gold) = near.Count == 0 ? ([], GoldMaking.Nothing) : await MarryAsync(_ask, sources, sent, cancellationToken).ConfigureAwait(false);
                one = GoldMaking.Json(sources, steps, gold);
                bool stands = GoldMaking.Stands(gold);
                one["message"] = stands ? $"Married with {gold.Sources.Count - 1}" : near.Count == 0 ? "Nothing is close to it, so no model was asked." : gold.Dropped.Length > 0 ? $"Taken out: {gold.Dropped}" : "Nothing close to it is the same matter.";
                if (stands)
                {
                    made++;
                    married.UnionWith(sources.Where(source => gold.Sources.Contains(source.Label, StringComparer.Ordinal)).Select(source => source.Id));
                }
            }
            catch (SilverTools.StepFailed error)
            {
                one = new JsonObject { ["memory"] = memory.Memory, ["message"] = $"{GoldMaking.FailedPrefix}{error.Message}" };
            }
            one["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
            told.Add((JsonNode)one);
        }
        return new JsonObject { ["message"] = $"{fresh.Count} Silver looked back from, {made} Gold made, shown and not kept, {PromptTable.Used(prompts)}", ["memories"] = told };
    }

    // The prompts in use, in order, each handed the memories and the Gold as the one before left it. Once none is standing there is nothing to improve, so no more are asked.
    public static async Task<(IReadOnlyList<GoldMaking.Step> Steps, GoldMaking.Draft Gold)> MarryAsync(SilverTools.Ask ask, IReadOnlyList<GoldMaking.Source> sources, IReadOnlyList<ModelPrompt> prompts, CancellationToken cancellationToken)
    {
        var zone = DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc;
        var gold = GoldMaking.Nothing;
        var steps = new List<GoldMaking.Step>();
        foreach (var prompt in prompts)
        {
            gold = GoldMaking.Changed(gold, await SilverTools.AskAsync(ask, prompt, GoldMaking.Handed(sources, gold, zone), GoldMaking.ReadChange, cancellationToken).ConfigureAwait(false), sources);
            steps.Add(new GoldMaking.Step(prompt.Name, gold));
            if (!GoldMaking.Stands(gold))
                break;
        }
        return (steps, gold);
    }
}
