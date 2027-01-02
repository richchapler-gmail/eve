using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_prompts, every prompt eve sends to a model as it is in force, and set_prompt, one's next version or a new one; and InForceAsync, private, which a job
// asks for its prompts as it runs. decision-a-prompts-words-are-data
public sealed class PromptTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<CancellationToken, Task<Func<ModelJob, (string Size, string? Model)>>> _runsOn;
    private readonly Func<CancellationToken, Task<CostRateTable>>? _rates;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string>? _warn;
    private readonly Action<string>? _say;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly PromptsLookedAt? _lookedAt;
    private readonly Func<CancellationToken, Task<KnownNodeTypes>> _types;
    private volatile LastRead _lastRead = new([], DateTimeOffset.MinValue);

    // Kept for the prompt every turn is chunked by, so a loaded history costs a read a minute and not one a turn; a change is in use within it.
    public static readonly TimeSpan WordsKept = TimeSpan.FromMinutes(1);

    private sealed record LastRead(IReadOnlyList<PromptTable.Version> Versions, DateTimeOffset At);

    public PromptTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command,
        Func<CancellationToken, Task<Func<ModelJob, (string Size, string? Model)>>> runsOn, Func<DateTimeOffset>? now = null, Action<string>? warn = null, Func<CancellationToken, Task<CostRateTable>>? rates = null, Func<TimeSpan, CancellationToken, Task>? delay = null, PromptsLookedAt? lookedAt = null,
        Func<CancellationToken, Task<KnownNodeTypes>>? types = null, Action<string>? say = null)
    {
        _say = say;
        _types = types ?? (static _ => Task.FromResult(KnownNodeTypes.BuiltWith));
        _lookedAt = lookedAt;
        _query = query;
        _command = command;
        _runsOn = runsOn;
        _rates = rates;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _warn = warn;
        _delay = delay ?? Task.Delay;
    }

    // The newest version of each prompt kept in the table. A read that fails gives the last ones read, or none, when the code's words run, so a busy database stops no job.
    public async Task<IReadOnlyList<PromptTable.Version>> InForceAsync(CancellationToken cancellationToken)
    {
        try
        {
            _lastRead = new LastRead(PromptTable.Read(await _query(PromptTable.InForceQuery, cancellationToken).ConfigureAwait(false)), _now());
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warn?.Invoke($"The prompts could not be read, so {(_lastRead.Versions.Count == 0 ? "the words in the code" : "the last ones read")} are used: {ExceptionText.Of(error)}");
            _lastRead = _lastRead with { At = _now() };
        }
        return _lastRead.Versions;
    }

    // One prompt the code asks for by name, as it is in force, from the table as it was read in the last minute.
    public async Task<ModelPrompt> KeptAsync(ModelPrompt prompt, CancellationToken cancellationToken)
        => PromptTable.InForce(prompt, _now() - _lastRead.At < WordsKept ? _lastRead.Versions : await InForceAsync(cancellationToken).ConfigureAwait(false));

    // A tier's prompts in use, in their order, from the table as it was read in the last minute.
    public async Task<IReadOnlyList<ModelPrompt>> InUseAsync(PromptTable.Tier tier, CancellationToken cancellationToken)
        => PromptTable.InUse(tier, _now() - _lastRead.At < WordsKept ? _lastRead.Versions : await InForceAsync(cancellationToken).ConfigureAwait(false));

    // What a call of each prompt costs now. A cost that can't be read leaves the figures out and never the words.
    private async Task<Func<ModelPrompt, JsonObject?>?> CostsAsync(Func<ModelJob, (string Size, string? Model)> runsOn, IReadOnlyList<PromptTable.Version> versions, CancellationToken cancellationToken)
    {
        if (_rates is null)
            return null;
        try
        {
            var prompts = ModelPrompts.Listed(versions).Select(each => each.Prompt).ToList();
            var calls = _query(PromptCosts.Query(prompts, versions), cancellationToken);
            var rates = await _rates(cancellationToken).ConfigureAwait(false);
            var read = PromptCosts.Read(await calls.ConfigureAwait(false));
            return prompt => PromptCosts.Of(prompt, prompts, runsOn(prompt.Job).Model, read, rates, _now());
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warn?.Invoke($"What each prompt costs could not be read, so the prompts are given without it: {ExceptionText.Of(error)}");
            return null;
        }
    }

    // Null where no list is kept. One that can't be read shows a prompt to be looked at again, and never hides one.
    private async Task<IReadOnlyDictionary<string, int>?> LookedAtAsync(CancellationToken cancellationToken)
    {
        if (_lookedAt is null)
            return null;
        try
        {
            return await _lookedAt.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warn?.Invoke($"Which prompts were looked at could not be read, so more may stand on To Review than should: {ExceptionText.Of(error)}");
            return new Dictionary<string, int>();
        }
    }

    // A failed read fails here, since the page would otherwise show words that may not be the ones in force.
    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string name = (JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty).Trim();
        var read = _query(PromptTable.InForceQuery, cancellationToken);
        var marks = LookedAtAsync(cancellationToken);
        var runsOn = await _runsOn(cancellationToken).ConfigureAwait(false);
        var versions = PromptTable.Read(await read.ConfigureAwait(false));
        var lookedAt = await marks.ConfigureAwait(false);
        var answer = ModelPrompts.Answer(name, runsOn, versions, await CostsAsync(runsOn, versions, cancellationToken).ConfigureAwait(false), lookedAt, await _types(cancellationToken).ConfigureAwait(false));
        if (body[PromptTable.HistoryField] is JsonValue flag && flag.TryGetValue(out bool history) && history && PromptTable.Named(name, versions) is { } kept)
        {
            var all = await HistoryAsync(kept, cancellationToken).ConfigureAwait(false);
            answer["history"] = PromptTable.History(all);
            if (lookedAt is not null)
                answer["changed"] = PromptTable.SinceLookedAt(all, PromptsLookedAt.Of(lookedAt, PromptTable.IdOf(kept.Prompt)));
        }
        return answer;
    }

    // From the web page it saves at once; a chat's call waits for the person's press on that page, by OwnerPress, unless SetApprovedAsync finds their yes.
    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string name = (JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty).Trim();
        var all = PromptTable.Read(await _query(PromptTable.InForceQuery, cancellationToken).ConfigureAwait(false));
        if (PromptTable.Named(name, all) is not { } kept)
        {
            string changeable = $"These can be changed here: {string.Join("; ", PromptTable.Standing(all).Select(each => each.Prompt.Name))}.";
            return ModelPrompts.Listed(all).Any(each => string.Equals(each.Prompt.Name, name, StringComparison.OrdinalIgnoreCase)) ? Refused($"Not saved: {name} still has its words in eve's code. {changeable}")
                : JsonKinds.StringOrNull(body[PromptTable.TierField]) is not { Length: > 0 } ? Refused($"Not saved: no prompt is named {name}. To add it, say which {PromptTable.TierField} it is for. {changeable}")
                : PromptTable.Add(body, all, _now()) is ({ } first, _) ? await SaveAsync(first, [], all, cancellationToken).ConfigureAwait(false)
                : Refused(PromptTable.Add(body, all, _now()).Refusal!);
        }
        // The press that let it through was asked to add one, and not to change this.
        if (JsonKinds.StringOrNull(body[PromptTable.TierField]) is { Length: > 0 })
            return Refused($"Not saved: eve already has a prompt named {kept.Prompt.Name}. Leave {PromptTable.TierField} out to change it, or give the new one a name of its own.");
        if (body[PromptTable.LookedAtField] is not null)
            return await MarkAsync(body, kept, all, cancellationToken).ConfigureAwait(false);
        string newName = (JsonKinds.StringOrNull(body[PromptTable.NewNameField]) ?? string.Empty).Trim();
        if (ModelPrompts.Listed(all).Any(each => each.Kept is null && string.Equals(each.Prompt.Name, newName, StringComparison.OrdinalIgnoreCase)))
            return Refused($"Not saved: another prompt is named {newName}.");
        var versions = await HistoryAsync(kept, cancellationToken).ConfigureAwait(false);
        if (versions.Count == 0)
        {
            // The deploy gives each prompt its first version; one saved before that would leave the words eve was built with out of its history.
            await _command(PromptTable.SeedCommand, cancellationToken).ConfigureAwait(false);
            versions = await HistoryAsync(kept, cancellationToken).ConfigureAwait(false);
        }
        if (versions.Count == 0)
            return Refused($"Not saved: {kept.Prompt.Name} has no first version, and one could not be written.");
        var (version, refusal) = PromptTable.Change(body, kept, versions, _now(), all);
        if (version is null)
            return Refused(refusal!);
        var saved = await SaveAsync(version, versions, all, cancellationToken).ConfigureAwait(false);
        // Moved, renamed or turned on, its words are the ones already looked at.
        if (version.Words == versions[0].Words && _lookedAt is not null && await LookedAtAsync(cancellationToken).ConfigureAwait(false) is { } marks && PromptTable.LookedAt(versions[0], PromptsLookedAt.Of(marks, version.PromptId)))
            await KeepLookedAtAsync(version, saved, cancellationToken).ConfigureAwait(false);
        return saved;
    }

    // The save stands whether or not this does, so a failure here is said in Logs alone.
    private async Task KeepLookedAtAsync(PromptTable.Version version, JsonObject saved, CancellationToken cancellationToken)
    {
        try
        {
            await _lookedAt!.MarkAsync(version.PromptId, version.Number, cancellationToken).ConfigureAwait(false);
            saved["prompts"]![0]!["review"] = string.Empty;
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _warn?.Invoke($"{version.Name} was saved, and could not be marked as looked at: {ExceptionText.Of(error)}");
        }
    }

    // Looked At, pressed: the version the person had before them, which is refused where a newer one has been saved since. Nothing of the prompt changes.
    private async Task<JsonNode?> MarkAsync(JsonObject body, PromptTable.Kept kept, IReadOnlyList<PromptTable.Version> all, CancellationToken cancellationToken)
    {
        string name = kept.Prompt.Name;
        if (_lookedAt is null || kept.Prompt.Version is not { } newest || body[PromptTable.LookedAtField] is not JsonValue given || !given.TryGetValue(out int looked))
            return Refused($"Not marked: {PromptTable.LookedAtField} is the number of the version of {name} that was looked at.");
        if (looked != newest)
            return Refused($"Not marked: {name} was changed since you read it, and is at version {newest} now. Read it again first.");
        await _lookedAt.MarkAsync(PromptTable.IdOf(kept.Prompt), newest, cancellationToken).ConfigureAwait(false);
        var runsOn = await _runsOn(cancellationToken).ConfigureAwait(false);
        var answer = ModelPrompts.Answer(name, runsOn, all, await CostsAsync(runsOn, all, cancellationToken).ConfigureAwait(false), await LookedAtAsync(cancellationToken).ConfigureAwait(false), await _types(cancellationToken).ConfigureAwait(false));
        answer["saved"] = true;
        answer["message"] = $"{name} looked at, version {newest}";
        return answer;
    }

    // A yes takes some seconds to reach the table it is looked for in, and an older one like it may stand there meanwhile, so whatever is found wanting is looked for again.
    public static readonly TimeSpan YesWaited = TimeSpan.FromSeconds(40);
    private static readonly TimeSpan YesLookedAgain = TimeSpan.FromSeconds(4);

    // From a chat: the new words saved where the person's own words, quoted, say yes to them; otherwise nothing, and why.
    private async Task<(JsonNode? Saved, string Why)> SetApprovedAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (JsonKinds.StringOrNull(body[ApprovedWording.QuoteField])?.Trim() is not { Length: > 0 } quote || JsonKinds.StringOrNull(body[OwnerPress.UserIdField]) is not { Length: > 0 } person)
            return (null, string.Empty);
        if (!ApprovedWording.Covers(body))
            return (null, ApprovedWording.NotCovered);
        var all = PromptTable.Read(await _query(PromptTable.InForceQuery, cancellationToken).ConfigureAwait(false));
        string words = (JsonKinds.StringOrNull(body[PromptTable.WordsField]) ?? string.Empty).Trim().Replace("\r\n", "\n", StringComparison.Ordinal);
        if (PromptTable.Named((JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty).Trim(), all) is not { } kept || kept.Prompt.Version is not { } version || words.Length == 0)
            return (null, ApprovedWording.NotCovered);

        var until = _now() + YesWaited;
        string why;
        while ((why = ApprovedWording.Why(ApprovedWording.Read(await _query(ApprovedWording.Query(person), cancellationToken).ConfigureAwait(false)), quote, kept.Prompt.Words, words, _now())).Length > 0 && _now() < until)
            await _delay(YesLookedAgain, cancellationToken).ConfigureAwait(false);
        if (why.Length > 0)
            return (null, why);

        var approved = (JsonObject)body.DeepClone();
        approved[PromptTable.AskedInChatField] = true;
        approved[PromptTable.BecauseField] = $"You said: \"{quote}\" {JsonKinds.StringOrNull(body[PromptTable.BecauseField])}".Trim();
        // The yes was held against this version's words, so a change made since is not written over.
        approved[PromptTable.ReadVersionField] ??= version;
        return (await SetAsync(approved, cancellationToken).ConfigureAwait(false), string.Empty);
    }

    // New words pe has passed, saved with what she said of them; or why not.
    private async Task<JsonNode?> SetReviewedAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (kept, refusal) = PromptReview.Read(body);
        if (kept is null)
            return Refused(refusal!);
        var reviewed = (JsonObject)body.DeepClone();
        reviewed[PromptTable.AskedInChatField] = true;
        reviewed[PromptTable.BecauseField] = $"{kept} {JsonKinds.StringOrNull(body[PromptTable.BecauseField])}".Trim();
        return await SetAsync(reviewed, cancellationToken).ConfigureAwait(false);
    }

    // What a chat gets: new words saved where the person said yes to them or pe passed them, and refused otherwise; for anything else, an ask that waits for a press.
    public async Task<JsonNode?> SetFromChatAsync(OwnerPress press, JsonObject body, CancellationToken cancellationToken)
    {
        // Only the person knows whether they have read one.
        if (body[PromptTable.LookedAtField] is not null)
            return Refused("Not marked: a prompt is marked as looked at by the person, with Looked At on Settings, Prompts, To Review.");
        var (saved, why) = await SetApprovedAsync(body, cancellationToken).ConfigureAwait(false);
        // A prompt eve does not have still waits for a press, since it would run at once.
        bool reviewed = saved is null && body[PromptTable.WordsField] is not null && body[PromptTable.TierField] is null;
        if (reviewed)
            saved = await SetReviewedAsync(body, cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            if (saved["saved"]?.GetValue<bool>() == true)
            {
                _say?.Invoke($"{JsonKinds.StringOrNull(saved["prompts"]?[0]?["name"])} version {saved["history"]?[0]?["version"]} saved from a chat with no press, on {(reviewed ? "pe's review" : "the person's own yes")}");
                await press.DropAsync(PromptTable.SetFunctionName, body, [PromptTable.NameField, PromptTable.WordsField], cancellationToken).ConfigureAwait(false);
            }
            else if (why.Length > 0)
                saved["whyNotTheYes"] = why;
            return saved;
        }
        // Neither proved anything, so neither is kept beside what would run, where it could be read as his or as pe's.
        foreach (string field in PromptReview.Fields.Append(ApprovedWording.QuoteField))
            body.Remove(field);
        // By the id its rows are kept by, so an ask under its old name and one under its new are about one prompt.
        var versions = _now() - _lastRead.At < WordsKept ? _lastRead.Versions : await InForceAsync(cancellationToken).ConfigureAwait(false);
        string? about = PromptTable.Named(JsonKinds.StringOrNull(body[PromptTable.NameField]) ?? string.Empty, versions) is { } kept ? PromptTable.IdOf(kept.Prompt) : null;
        var asked = await press.AskAsync(PromptTable.SetFunctionName, body, cancellationToken, about).ConfigureAwait(false);
        if (why.Length > 0 && asked is JsonObject answer)
            answer["whyItWaits"] = why;
        return asked;
    }

    private async Task<JsonObject> SaveAsync(PromptTable.Version version, IReadOnlyList<PromptTable.Version> versions, IReadOnlyList<PromptTable.Version> all, CancellationToken cancellationToken)
    {
        await _command(PromptTable.AppendCommand(version), cancellationToken).ConfigureAwait(false);
        _lastRead = _lastRead with { At = DateTimeOffset.MinValue };
        var runsOn = await _runsOn(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PromptTable.Version> now = [version, .. all.Where(each => each.PromptId != version.PromptId)];
        var answer = ModelPrompts.Answer(version.Name, runsOn, now, await CostsAsync(runsOn, now, cancellationToken).ConfigureAwait(false), await LookedAtAsync(cancellationToken).ConfigureAwait(false), await _types(cancellationToken).ConfigureAwait(false));
        answer["history"] = PromptTable.History([version, .. versions]);
        answer["saved"] = true;
        answer["message"] = $"Saved as version {version.Number}. In use within a minute.";
        return answer;
    }

    private static JsonObject Refused(string why) => new() { ["saved"] = false, ["message"] = why };

    private async Task<IReadOnlyList<PromptTable.Version>> HistoryAsync(PromptTable.Kept kept, CancellationToken cancellationToken)
        => PromptTable.Read(await _query(PromptTable.HistoryQuery(PromptTable.IdOf(kept.Prompt)), cancellationToken).ConfigureAwait(false));
}
