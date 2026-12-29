using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_prompts, every prompt eve sends to a model as it is in force, and set_prompt, one's next version; and InForceAsync, private, which a job
// asks for its prompts as it runs. decision-a-prompts-words-are-data
public sealed class PromptTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<CancellationToken, Task<Func<ModelJob, string>>> _sizes;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _warn;
    private volatile IReadOnlyList<PromptTable.Version> _lastRead = [];

    public PromptTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command,
        Func<CancellationToken, Task<Func<ModelJob, string>>> sizes, Func<DateTimeOffset>? now = null, Action<string>? warn = null)
    {
        _query = query;
        _command = command;
        _sizes = sizes;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _warn = warn;
    }

    // The newest version of each prompt kept in the table. A read that fails gives the last ones read, or none, when the code's words run, so a busy database stops no job.
    public async Task<IReadOnlyList<PromptTable.Version>> InForceAsync(CancellationToken cancellationToken)
    {
        try
        {
            _lastRead = PromptTable.Read(await _query(PromptTable.InForceQuery, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warn?.Invoke($"The prompts could not be read, so {(_lastRead.Count == 0 ? "the words in the code" : "the last ones read")} are used: {ExceptionText.Of(error)}");
        }
        return _lastRead;
    }

    // A failed read fails here, since the page would otherwise show words that may not be the ones in force.
    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string name = (JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty).Trim();
        var versions = _query(PromptTable.InForceQuery, cancellationToken);
        var sizes = await _sizes(cancellationToken).ConfigureAwait(false);
        var answer = ModelPrompts.Answer(name, sizes, PromptTable.Read(await versions.ConfigureAwait(false)));
        if (body[PromptTable.HistoryField] is JsonValue flag && flag.TryGetValue(out bool history) && history && PromptTable.Named(name) is { } kept)
            answer["history"] = PromptTable.History(await HistoryAsync(kept, cancellationToken).ConfigureAwait(false));
        return answer;
    }

    // From the web page it saves at once; a chat's call waits for the person's press on that page, by OwnerPress.
    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string name = (JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty).Trim();
        if (PromptTable.Named(name) is not { } kept)
            return Refused(ModelPrompts.Names.Contains(name, StringComparer.OrdinalIgnoreCase)
                ? $"Not saved: {name} still has its words in eve's code. These can be changed here: {Changeable}."
                : $"Not saved: no prompt is named {name}. These can be changed here: {Changeable}.");
        var versions = await HistoryAsync(kept, cancellationToken).ConfigureAwait(false);
        if (versions.Count == 0)
        {
            // The deploy gives each prompt its first version; one saved before that would leave the words eve was built with out of its history.
            await _command(PromptTable.SeedCommand, cancellationToken).ConfigureAwait(false);
            versions = await HistoryAsync(kept, cancellationToken).ConfigureAwait(false);
        }
        if (versions.Count == 0)
            return Refused($"Not saved: {kept.Prompt.Name} has no first version, and one could not be written.");
        var (version, refusal) = PromptTable.Change(body, kept, versions, _now());
        if (version is null)
            return Refused(refusal!);
        await _command(PromptTable.AppendCommand(kept, version), cancellationToken).ConfigureAwait(false);
        var answer = ModelPrompts.Answer(kept.Prompt.Name, await _sizes(cancellationToken).ConfigureAwait(false), [version]);
        answer["history"] = PromptTable.History([version, .. versions]);
        answer["saved"] = true;
        answer["message"] = $"Saved as version {version.Number}. The next call uses it.";
        return answer;
    }

    private static string Changeable => string.Join("; ", PromptTable.All.Select(each => each.Prompt.Name));

    private static JsonObject Refused(string why) => new() { ["saved"] = false, ["message"] = why };

    private async Task<IReadOnlyList<PromptTable.Version>> HistoryAsync(PromptTable.Kept kept, CancellationToken cancellationToken)
        => PromptTable.Read(await _query(PromptTable.HistoryQuery(PromptTable.IdOf(kept.Prompt)), cancellationToken).ConfigureAwait(false));
}
