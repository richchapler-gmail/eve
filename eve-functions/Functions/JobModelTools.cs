using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_models and set_model, the model each of eve's own jobs runs on; and ForAsync, private, which each job asks before it calls one,
// so the page shows what runs. decision-each-jobs-model-is-chosen-in-settings
public sealed class JobModelTools
{
    // A choice is read at most once a minute on each copy of the app, so a turn's many chunk calls cost one read, and a change is in use within it.
    public static readonly TimeSpan ChoicesKept = TimeSpan.FromMinutes(1);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly ModelCatalog _catalog;
    private readonly Func<ModelJob, string> _deployed;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _warn;
    private volatile KeptChoices? _kept;

    private sealed record KeptChoices(IReadOnlyDictionary<string, JobModels.Choice> Choices, DateTimeOffset ReadAt);

    public JobModelTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, ModelCatalog catalog,
        Func<ModelJob, string> deployed, Func<DateTimeOffset>? now = null, Action<string>? warn = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _deployed = deployed ?? throw new ArgumentNullException(nameof(deployed));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _warn = warn;
    }

    // The exact model a job runs now. A read that fails keeps the last choices read, or the deployed models before any, so a busy database loses no memory.
    public async Task<string> ForAsync(ModelJob job, CancellationToken cancellationToken)
    {
        var kept = _kept;
        if (kept is null || _now() - kept.ReadAt >= ChoicesKept)
        {
            try
            {
                kept = new KeptChoices(await ReadAsync(cancellationToken).ConfigureAwait(false), _now());
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _warn?.Invoke($"The models chosen could not be read, so {job.Name} runs on {(kept is null ? "the deployed model" : "the last one read")}: {ExceptionText.Of(error)}");
                kept = new KeptChoices(kept?.Choices ?? new Dictionary<string, JobModels.Choice>(), _now());
            }
            _kept = kept;
        }
        return JobModels.ModelFor(job, kept.Choices, _catalog, _deployed);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
        => JobModels.Answer(await ReadAsync(cancellationToken).ConfigureAwait(false), _catalog, _deployed);

    // MCP tool: get_prompts, every prompt eve sends to a model with the size it runs on.
    public async Task<JsonNode?> GetPromptsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var choices = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return ModelPrompts.Answer((JsonKinds.StringOrNull(body[JobModels.NameField]) ?? string.Empty).Trim(), job => JobModels.SizeOf(job, choices, _catalog, _deployed));
    }

    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (command, refusal) = JobModels.Change(body, await ReadAsync(cancellationToken).ConfigureAwait(false), _catalog, _deployed, _now());
        if (command is not null)
        {
            await _command(command, cancellationToken).ConfigureAwait(false);
            _kept = null;
        }
        var answer = JobModels.Answer(await ReadAsync(cancellationToken).ConfigureAwait(false), _catalog, _deployed);
        answer["saved"] = refusal is null;
        answer["message"] = refusal ?? "Saved. In use within a minute.";
        return answer;
    }

    private async Task<IReadOnlyDictionary<string, JobModels.Choice>> ReadAsync(CancellationToken cancellationToken)
        => JobModels.Read(await _query(JobModels.LiveQuery, cancellationToken).ConfigureAwait(false), _catalog);
}
