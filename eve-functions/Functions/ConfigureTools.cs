using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_instructions and set_instruction, the instructions packed into every prompt; get_enrich_settings and set_enrich_settings, the
// two settings Enrich packs by and the chunkers' padding. Each change is a new version row, written straight to its
// table since the page reads it back the moment it saves.
public sealed class ConfigureTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public ConfigureTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetInstructionsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var instructions = InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false));
        // One of eve's own reads what is for it, whatever name it gives.
        if (AgentAccess.Asking(body) is { } agent)
            return ConfigureAnswer.Instructions(InstructionTable.For(instructions, agent));
        if (body["for"] is JsonValue asked && asked.TryGetValue(out string? given) && !string.IsNullOrWhiteSpace(given))
            return InstructionTable.Named(given) is { } name
                ? ConfigureAnswer.Instructions(InstructionTable.For(instructions, name))
                : new JsonObject { ["message"] = $"Nobody is named {given.Trim()}: for is Developers, Testers, one of eve's own by name, such as Cost Manager, or a person's user id." };
        var answer = ConfigureAnswer.Instructions(instructions);
        answer["agents"] = new JsonArray(InstructionTable.Groups.Concat((await _query(InstructionTable.AgentsQuery, cancellationToken).ConfigureAwait(false))
            .Select(row => AgentNames.Current(row.Text("Owner") ?? string.Empty)).Distinct().Order(StringComparer.Ordinal)).Select(name => (JsonNode?)name).ToArray());
        return answer;
    }

    public async Task<JsonNode?> SetInstructionAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (id, text, retired, refusal) = ConfigureAnswer.Instruction(body, _now());
        if (refusal is not null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        var instructions = InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false));
        var before = instructions.FirstOrDefault(instruction => instruction.Id == id);
        string words = text ?? before?.Text ?? string.Empty;
        int version = InstructionTable.ReadHighestVersion(await _query(InstructionTable.HighestVersionQuery(id!), cancellationToken).ConfigureAwait(false)) + 1;
        string by = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? who) && !string.IsNullOrWhiteSpace(who) ? who : "eve";
        if (ConfigureAnswer.For(body, by == "eve" ? string.Empty : by, before?.For) is not { } scope)
            return new JsonObject { ["saved"] = false, ["message"] = ConfigureAnswer.ForNobody };
        await _command(InstructionTable.AppendCommand(new Instruction(id!, version, _now(), by, words, retired, scope)), cancellationToken).ConfigureAwait(false);
        var answer = ConfigureAnswer.Instructions(InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false)));
        answer["saved"] = true;
        answer["message"] = retired ? "Deleted" : version == 1 ? "Added" : "Saved";
        return answer;
    }

    public async Task<JsonNode?> GetEnrichSettingsAsync(JsonObject body, CancellationToken cancellationToken)
        => await SettingsAnswerAsync(await LiveAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private async Task<JsonObject> SettingsAnswerAsync(IReadOnlyList<IReadOnlyList<KustoRow>> live, CancellationToken cancellationToken)
        => ConfigureAnswer.EnrichSettings(ConfigureAnswer.Settings(live), DecisionsTable.Read(await _query(RecallRules.DecisionsQuery, cancellationToken).ConfigureAwait(false)));

    public async Task<JsonNode?> SetEnrichSettingsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var rows = await LiveAsync(cancellationToken).ConfigureAwait(false);
        var (commands, refusal) = ConfigureAnswer.Change(body, ConfigureAnswer.Settings(rows), rows, _now());
        if (refusal is not null)
        {
            var unchanged = await SettingsAnswerAsync(rows, cancellationToken).ConfigureAwait(false);
            unchanged["saved"] = false;
            unchanged["message"] = refusal;
            return unchanged;
        }
        foreach (string command in commands)
            await _command(command, cancellationToken).ConfigureAwait(false);
        var answer = await SettingsAnswerAsync(await LiveAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        answer["saved"] = true;
        answer["message"] = $"Saved {commands.Count}";
        return answer;
    }

    // The same with no press on the page, from a chat or an identity that names no one, which may turn Gold's clock off and never on: words in something eve reads could ask for it, and it spends on every new memory from then on.
    public async Task<JsonNode?> SetEnrichSettingsWithNoPressAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (!ConfigureAnswer.OnlyFromThePage.Any(key => body[key] is JsonValue given && given.TryGetValue(out double value) && value > 0))
            return await SetEnrichSettingsAsync(body, cancellationToken).ConfigureAwait(false);
        var unchanged = await SettingsAnswerAsync(await LiveAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        (unchanged["saved"], unchanged["message"]) = (false, "Nothing was saved: Gold is made to run by itself only from eve's web page, under Settings, Packing. It can be turned off from anywhere.");
        return unchanged;
    }

    // MCP tools: get_assistant_name and set_assistant_name, the asking person's own, since the gateway names the person and the body cannot.
    public async Task<JsonNode?> GetAssistantNameAsync(JsonObject body, CancellationToken cancellationToken)
        => new JsonObject { ["name"] = await AssistantNameAsync(AskingUser(body), cancellationToken).ConfigureAwait(false) };

    public async Task<JsonNode?> SetAssistantNameAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string user = AskingUser(body);
        var (name, refusal) = AssistantNames.Checked(body["name"] is JsonValue given && given.TryGetValue(out string? text) ? text : null);
        if (refusal is null)
            await _command(AssistantNames.AppendCommand(user, name, AssistantNames.SavedOnWeb, _now()), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["name"] = await AssistantNameAsync(user, cancellationToken).ConfigureAwait(false),
            ["saved"] = refusal is null,
            ["message"] = refusal ?? "Saved",
        };
    }

    private static string AskingUser(JsonObject body)
        => body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? who) ? who ?? string.Empty : string.Empty;

    private async Task<string> AssistantNameAsync(string user, CancellationToken cancellationToken)
        => AssistantNames.Chosen((await _query(AssistantNames.LatestQuery(user), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Name") ?? string.Empty));

    private async Task<IReadOnlyList<IReadOnlyList<KustoRow>>> LiveAsync(CancellationToken cancellationToken)
        => await Task.WhenAll(ConfigureAnswer.SettingQueries.Select(query => _query(query, cancellationToken))).ConfigureAwait(false);
}
