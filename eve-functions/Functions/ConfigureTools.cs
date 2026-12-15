using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_instructions and set_instruction, the instructions packed into every prompt; get_enrich_settings and set_enrich_settings, the
// six settings Enrich packs by, with the models summaries run on beside them to read. Each change is a new version row, written straight to its
// table since the page reads it back the moment it saves.
public sealed class ConfigureTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;
    private readonly IReadOnlyList<ConfigureAnswer.SummaryModel> _models;

    public ConfigureTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null,
        IReadOnlyList<ConfigureAnswer.SummaryModel>? models = null)
    {
        _models = models ?? ConfigureAnswer.SummaryModels(null, null);
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetInstructionsAsync(JsonObject body, CancellationToken cancellationToken)
        => ConfigureAnswer.Instructions(InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false)));

    public async Task<JsonNode?> SetInstructionAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (id, text, retired, refusal) = ConfigureAnswer.Instruction(body, _now());
        if (refusal is not null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        var instructions = InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false));
        string words = text ?? instructions.FirstOrDefault(instruction => instruction.Id == id)?.Text ?? string.Empty;
        int version = InstructionTable.ReadHighestVersion(await _query(InstructionTable.HighestVersionQuery(id!), cancellationToken).ConfigureAwait(false)) + 1;
        string by = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? who) && !string.IsNullOrWhiteSpace(who) ? who : "eve";
        await _command(InstructionTable.AppendCommand(new Instruction(id!, version, _now(), by, words, retired)), cancellationToken).ConfigureAwait(false);
        var answer = ConfigureAnswer.Instructions(InstructionTable.Read(await _query(InstructionTable.ActiveQuery, cancellationToken).ConfigureAwait(false)));
        answer["saved"] = true;
        answer["message"] = retired ? "Deleted" : version == 1 ? "Added" : "Saved";
        return answer;
    }

    public async Task<JsonNode?> GetEnrichSettingsAsync(JsonObject body, CancellationToken cancellationToken)
        => ConfigureAnswer.EnrichSettings(ConfigureAnswer.Settings(await LiveAsync(cancellationToken).ConfigureAwait(false)), _models);

    public async Task<JsonNode?> SetEnrichSettingsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var rows = await LiveAsync(cancellationToken).ConfigureAwait(false);
        var (commands, refusal) = ConfigureAnswer.Change(body, ConfigureAnswer.Settings(rows), rows, _now());
        if (refusal is not null)
        {
            var unchanged = ConfigureAnswer.EnrichSettings(ConfigureAnswer.Settings(rows), _models);
            unchanged["saved"] = false;
            unchanged["message"] = refusal;
            return unchanged;
        }
        foreach (string command in commands)
            await _command(command, cancellationToken).ConfigureAwait(false);
        var answer = ConfigureAnswer.EnrichSettings(ConfigureAnswer.Settings(await LiveAsync(cancellationToken).ConfigureAwait(false)), _models);
        answer["saved"] = true;
        answer["message"] = $"Saved {commands.Count}";
        return answer;
    }

    private async Task<IReadOnlyList<IReadOnlyList<KustoRow>>> LiveAsync(CancellationToken cancellationToken)
        => await Task.WhenAll(ConfigureAnswer.SettingQueries.Select(query => _query(query, cancellationToken))).ConfigureAwait(false);
}
