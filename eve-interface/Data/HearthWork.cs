using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// Where a request for Hearth waits and its answer comes back: one record per request, kept apart from everything else eve stores, so
// what Hearth may read is only what was asked of it.
public interface IHearthWorkStore
{
    Task WriteRequestAsync(string id, string request, CancellationToken cancellationToken);

    // The requests waiting, each with when it was written, oldest first.
    Task<IReadOnlyList<(string Id, string Request, DateTimeOffset Written)>> ListRequestsAsync(CancellationToken cancellationToken);

    Task DeleteRequestAsync(string id, CancellationToken cancellationToken);

    Task WriteAnswerAsync(string id, string answer, CancellationToken cancellationToken);

    // The answer and its removal in one, so an answer is read once; null while none has come.
    Task<string?> TakeAnswerAsync(string id, CancellationToken cancellationToken);

    // What eve keeps about Hearth itself, by name: that it is stopped, and when it last called in. Null when nothing is kept under the name.
    Task<string?> ReadRecordAsync(string name, CancellationToken cancellationToken);

    Task WriteRecordAsync(string name, string record, CancellationToken cancellationToken);

    Task DeleteRecordAsync(string name, CancellationToken cancellationToken);
}

// What a caller sent, turned away before any work with why in its own words, so Logs warns of it and triage_errors makes no error of it.
public sealed class RefusedInputException(string message) : ArgumentException(message);

// Eve Remote's way in: eve writes a request, Hearth's service, which only calls out, takes it and sends back its answer, so nothing on
// Hearth listens. `decision-a-device-proves-itself-with-a-token-signed-by-its-tpm-key`
public sealed class HearthWork
{
    public const string GetStatusFunctionName = "get_hearth_status";
    public const string StopFunctionName = "stop_hearth";
    public const string StartFunctionName = "start_hearth";
    public const string TakeFunctionName = "take_hearth_work";
    public const string CompleteFunctionName = "complete_hearth_work";
    public const string ContainerName = "hearth-work";
    public const string StatusJob = "status";
    public const string GatherChangeJob = "gather_change";
    public const string ListMemoryFilesFunctionName = "list_memory_files";
    public const string ReadMemoryFileFunctionName = "read_memory_file";
    public const string WriteMemoryFileFunctionName = "write_memory_file";
    public const string RunJobFunctionName = "run_hearth_job";
    // A job goes by its tool's name, so what Hearth refuses reads as what was asked.
    public const string ListMemoryFilesJob = ListMemoryFilesFunctionName;
    public const string ReadMemoryFileJob = ReadMemoryFileFunctionName;
    public const string WriteMemoryFileJob = WriteMemoryFileFunctionName;
    public const string NameField = "name";
    public const string VersionField = "version";
    public const string PartField = "part";
    public const string PartsField = "parts";
    public const string TextField = "text";
    public const string Sha256Field = "sha256";
    public const string ReplacesField = "replaces";
    public const string PullField = "pull";
    public const string CommitField = "commit";
    public const string GatheredField = "gathered";
    public const string FailedField = "failed";
    public const string IdField = "id";
    public const string JobField = "job";
    public const string AskedAtField = "askedAt";
    public const string AnswerField = "answer";
    public const string WorkField = "work";
    public const string StoppedField = "stopped";
    public const string StoppedAtField = "stoppedAt";
    public const string LastCalledField = "lastCalledAt";
    // On a request Hearth was handed and gave no answer to in time: it may have been done all the same.
    public const string MayBeDoneField = "mayBeDone";

    public const string StoppedRecord = "stopped";
    public const string LastCalledRecord = "last-called";
    public const string NumberRecord = "number";

    // The number eve gives Hearth in each answer, the one Hearth signed into its token, and the header the gateway hands that one on in.
    // `decision-hearth-signs-a-number-eve-makes-fresh`
    public const string NumberField = "number";
    public const string SignedNumberField = "signedNumber";
    public const string SignedNumberHeader = "Eve-Device-Number";

    // The one machine whose key the gateway's device door trusts, named as Hearth's rebuild names it (tools/hearth/autounattend.xml).
    public const string DeviceName = "Hearth";

    // The door's path, beside the web interface's, which is the instance's prefix, since two APIs cannot share one path.
    public static string DevicePath(string prefix) => prefix + "-device";

    // The door's address as Hearth's service reaches it, worked out from the web interface's address it is already given; null when that is no
    // single-segment https address, so a device given nothing usable never calls out.
    public static string? DeviceRouteFromWebInterface(string? webInterface)
    {
        if (!Uri.TryCreate(webInterface, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return null;
        string prefix = uri.AbsolutePath.Trim('/');
        if (prefix.Length == 0 || prefix.Contains('/'))
            return null;
        return $"{uri.GetLeftPart(UriPartial.Authority)}/{DevicePath(prefix)}";
    }

    // How long a chat waits for Hearth, and how long an unanswered request stays: past that the asker has given up, so Hearth is not handed it.
    public static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(30);
    // Longer than Hearth gives itself to gather a change, with the seconds until it next calls.
    public static readonly TimeSpan GatherWait = TimeSpan.FromSeconds(50);
    // About 45,000 tokens, enough for the largest changes read so far with what they use beside them.
    public const int MostCharactersGathered = 160_000;
    public static readonly TimeSpan RequestLife = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan AnswerCheck = TimeSpan.FromSeconds(1);

    // Hearth calls every five seconds, so its last call is written at most once a minute, and one three minutes old means it is not calling.
    public static readonly TimeSpan CallKept = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan CallsExpected = TimeSpan.FromMinutes(3);

    // How long a number is the newest; it is taken as long again after that, so a token signed just before the change still works.
    public static readonly TimeSpan NumberLife = TimeSpan.FromMinutes(5);

    private readonly IHearthWorkStore _store;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<string>? _log;
    private Numbers? _numbers;

    public HearthWork(IHearthWorkStore store, Func<DateTimeOffset> now, Func<TimeSpan, CancellationToken, Task> delay, Action<string>? log = null)
    {
        _log = log;
        _store = store;
        _now = now;
        _delay = delay;
    }

    // MCP tool: stop_hearth cuts Hearth off until start_hearth. The stop is a record no deploy writes, checked before Hearth is asked, handed
    // or heard, so it holds whatever key the door trusts. `decision-stopping-hearth-is-a-record-no-deploy-writes`
    public async Task<JsonNode?> StopAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? since = await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false);
        if (since is null)
        {
            since = _now().ToString("O");
            await _store.WriteRecordAsync(StoppedRecord, since, cancellationToken).ConfigureAwait(false);
            _log?.Invoke($"Hearth stopped by {Asker(body)}");
        }
        await ClearRequestsAsync(cancellationToken).ConfigureAwait(false);
        return new JsonObject { [StoppedField] = true, [StoppedAtField] = since };
    }

    // MCP tool: start_hearth lets Hearth work again, with nothing asked before now still waiting for it.
    public async Task<JsonNode?> StartAsync(JsonObject body, CancellationToken cancellationToken)
    {
        await ClearRequestsAsync(cancellationToken).ConfigureAwait(false);
        if (await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false) is not null)
        {
            await _store.DeleteRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false);
            _log?.Invoke($"Hearth started by {Asker(body)}");
        }
        return new JsonObject { [StoppedField] = false };
    }

    private static string Asker(JsonObject body) => body["userId"]?.ToString() ?? "eve";

    private async Task ClearRequestsAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, _, _) in await _store.ListRequestsAsync(cancellationToken).ConfigureAwait(false))
            await _store.DeleteRequestAsync(id, cancellationToken).ConfigureAwait(false);
    }

    // The answer when Hearth gave none: why, whether it is stopped and when it last called in.
    private static JsonObject NoAnswer(DateTimeOffset asked, string? stoppedAt, string? lastCalled, string reason) => new()
    {
        ["answered"] = false,
        ["askedAt"] = asked.ToString("O"),
        [StoppedField] = stoppedAt is not null,
        [StoppedAtField] = stoppedAt,
        [LastCalledField] = lastCalled,
        ["reason"] = reason,
    };

    // MCP tool: get_hearth_status asks Hearth how it is and waits for its answer, or says plainly that it did not come; at once when Hearth
    // is stopped or not calling in, since then no answer can.
    public async Task<JsonNode?> GetStatusAsync(JsonObject body, CancellationToken cancellationToken)
        => await AskAsync(new JsonObject { [JobField] = StatusJob }, AnswerWait, cancellationToken).ConfigureAwait(false);

    // MCP tool: list_memory_files, the memory files Hearth holds, each with its size, its sha256 and its earlier versions.
    // decision-the-memory-files-on-hearth-are-the-ones-that-count
    public async Task<JsonNode?> ListMemoryFilesAsync(JsonObject body, CancellationToken cancellationToken)
        => await AskAndTellAsync(body, new JsonObject { [JobField] = ListMemoryFilesJob }, "every name", cancellationToken).ConfigureAwait(false);

    // MCP tool: read_memory_file, one part of one memory file as Hearth holds it, or of an earlier version.
    public async Task<JsonNode?> ReadMemoryFileAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (name, version, part) = Checked(() => (MemoryFileRules.Name(body), MemoryFileRules.Text(body, VersionField), MemoryFileRules.Number(body, PartField, 1)));
        return await AskAndTellAsync(body, new JsonObject { [JobField] = ReadMemoryFileJob, [NameField] = name, [VersionField] = version, [PartField] = part },
            $"{name} part {part}", cancellationToken).ConfigureAwait(false);
    }

    // MCP tool: write_memory_file, one part of a memory file, put in place by Hearth once every part is there and together they are what the writer said.
    public async Task<JsonNode?> WriteMemoryFileAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (name, sha, replaces) = Checked(() => (MemoryFileRules.Name(body), MemoryFileRules.Sha(body, Sha256Field), MemoryFileRules.Text(body, ReplacesField)));
        var (part, parts) = Checked(() => (MemoryFileRules.Number(body, PartField, 1), MemoryFileRules.Number(body, PartsField, 1)));
        string text = (body[TextField] as JsonValue)?.TryGetValue(out string? given) == true ? given : "";
        Checked(() => { MemoryFileRules.CheckPart(text, part, parts); return true; });
        return await AskAndTellAsync(body, new JsonObject
        {
            [JobField] = WriteMemoryFileJob, [NameField] = name, [PartField] = part, [PartsField] = parts, [Sha256Field] = sha, [ReplacesField] = replaces, [TextField] = text,
        }, $"{name} part {part} of {parts}, {text.Length:N0} characters", cancellationToken).ConfigureAwait(false);
    }

    // MCP tool: run_hearth_job, one job from the list in HearthJobs, never a command.
    public async Task<JsonNode?> RunJobAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var request = Checked(() => HearthJobs.Request(body));
        return await AskAndTellAsync(body, request, HearthJobs.Describe(request), cancellationToken).ConfigureAwait(false);
    }

    // MCP tool: list_hearth_photos, a page of the pictures in Hearth's Photos folder, each drawn small.
    public Task<JsonNode?> ListPhotosAsync(JsonObject body, CancellationToken cancellationToken)
        => AskSealedAsync(body, HearthPhotos.ListFunctionName, "a page of small pictures", cancellationToken);

    // MCP tool: get_hearth_photo, one of them drawn large enough to see whole.
    public Task<JsonNode?> GetPhotoAsync(JsonObject body, CancellationToken cancellationToken)
        => AskSealedAsync(body, HearthPhotos.GetFunctionName, "one picture", cancellationToken);

    // Hearth locks these answers to a key held here alone, and Logs are told no picture's name.
    private async Task<JsonNode?> AskSealedAsync(JsonObject body, string job, string what, CancellationToken cancellationToken)
    {
        var request = Checked(() => HearthPhotos.Request(job, body));
        using var seal = new SealedAnswer();
        request[SealedAnswer.KeyField] = seal.PublicKey;
        var said = await AskAndTellAsync(body, request, what, cancellationToken).ConfigureAwait(false);
        if (said?[AnswerField] is JsonObject answer && answer[SealedAnswer.WordsField] is not null)
            said[AnswerField] = seal.Open(answer);
        return said;
    }

    // A check of what the caller sent, before Hearth is asked; Hearth runs the same checks, where a failure is not a caller's to mend.
    private static T Checked<T>(Func<T> check)
    {
        try { return check(); }
        catch (ArgumentException refused) { throw new RefusedInputException(refused.Message); }
    }

    // Each call told in Logs by its file and size or its inputs, never its words, with who asked and whether Hearth did it; one handed over with no answer heard may have
    // been done, so it is told as not known.
    private async Task<JsonNode?> AskAndTellAsync(JsonObject body, JsonObject request, string what, CancellationToken cancellationToken)
    {
        string job = request[JobField]!.GetValue<string>();
        if (HearthJobs.IsJob(job))
            job = $"{RunJobFunctionName} {job}";
        void Tell(string outcome) => _log?.Invoke($"{job}: {what}, asked by {Asker(body)}, {outcome}");
        JsonObject said;
        try { said = await AskAsync(request, AnswerWait, cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Tell("not known: the caller left before Hearth answered");
            throw;
        }
        var answer = said[AnswerField] as JsonObject;
        string? failed = (answer?[FailedField] ?? answer?["refused"] ?? said["reason"])?.ToString();
        Tell(failed is null ? "done" : (said[MayBeDoneField] is null ? "not done: " : "not known: ") + failed);
        return said;
    }

    // Private, run by run_waiting_jobs: what Hearth picked from its own copy of the code for one pull request at one commit, or why there is none, so
    // the asker reads GitHub itself instead.
    public async Task<(string? Text, string Reason)> GatherChangeAsync(int pull, string commit, CancellationToken cancellationToken)
    {
        var said = await AskAsync(new JsonObject { [JobField] = GatherChangeJob, [PullField] = pull, [CommitField] = commit }, GatherWait, cancellationToken).ConfigureAwait(false);
        var answer = said[AnswerField] as JsonObject;
        if ((answer?[GatheredField] as JsonValue)?.TryGetValue(out string? text) == true && text.Length > 0)
            return (text.Length <= MostCharactersGathered * 2 ? text : text[..(MostCharactersGathered * 2)], "");
        return (null, (answer?[FailedField] ?? answer?["refused"] ?? said["reason"])?.ToString() ?? "Hearth's answer held no change");
    }

    private async Task<JsonObject> AskAsync(JsonObject request, TimeSpan wait, CancellationToken cancellationToken)
    {
        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset asked = _now();
        string? lastCalled = await _store.ReadRecordAsync(LastCalledRecord, cancellationToken).ConfigureAwait(false);
        if (await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false) is { } stoppedAt)
            return NoAnswer(asked, stoppedAt, lastCalled, $"Hearth is stopped: it is asked nothing and handed nothing until {StartFunctionName}");
        if (lastCalled is null)
            return NoAnswer(asked, null, null, "Hearth has never called in: its service is not installed, or the door does not trust its key yet");
        if (!CalledWithin(lastCalled, asked, CallsExpected))
            return NoAnswer(asked, null, lastCalled, "Hearth has stopped calling in: it may be off, asleep or offline, or still updating to a build that signs eve's number");

        request[IdField] = id;
        request[AskedAtField] = asked.ToString("O");
        await _store.WriteRequestAsync(id, request.ToJsonString(), cancellationToken).ConfigureAwait(false);

        try
        {
            while (_now() - asked < wait)
            {
                if (await _store.TakeAnswerAsync(id, cancellationToken).ConfigureAwait(false) is { } answer)
                    return Answered(answer);
                await _delay(AnswerCheck, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The page that asked was closed.
            await GiveUpAsync().ConfigureAwait(false);
            throw;
        }

        if (await GiveUpAsync().ConfigureAwait(false) is { } late)
            return Answered(late);
        var none = NoAnswer(asked, await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false), lastCalled,
            $"Hearth did not answer in {wait.TotalSeconds:0} seconds: it may be off, asleep or offline, or was stopped while asked");
        none[MayBeDoneField] = true;
        return none;

        JsonObject Answered(string answer)
            => new() { ["answered"] = true, ["askedAt"] = asked.ToString("O"), [StoppedField] = false, [LastCalledField] = lastCalled, [AnswerField] = ParseOrText(answer) };

        // The request goes with the wait, then an answer that came just as it ended, since an answer can hold private words and nobody else would take it.
        async Task<string?> GiveUpAsync()
        {
            await _store.DeleteRequestAsync(id, CancellationToken.None).ConfigureAwait(false);
            return await _store.TakeAnswerAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static bool CalledWithin(string lastCalled, DateTimeOffset now, TimeSpan span)
        => DateTimeOffset.TryParse(lastCalled, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var called) && now - called < span;

    private sealed record Numbers(string Newest, string? Before, DateTimeOffset MadeAt);

    // The signed number as the gateway read it from the checked token, over anything the caller's own body claims.
    public static JsonObject WithSignedNumber(JsonObject body, string? signed)
    {
        body[SignedNumberField] = signed;
        return body;
    }

    // Kept in the store for every copy of the function app, and in memory while it is the newest, since Hearth calls every five seconds.
    private async Task<Numbers> NumbersAsync(bool readAgain, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        if (!readAgain && _numbers is { } known && now - known.MadeAt < NumberLife)
            return known;
        var kept = ReadNumbers(await _store.ReadRecordAsync(NumberRecord, cancellationToken).ConfigureAwait(false));
        if (kept is null || now - kept.MadeAt >= NumberLife)
        {
            string? before = kept is not null && now - kept.MadeAt < NumberLife * 2 ? kept.Newest : null;
            kept = new Numbers(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), before, now);
            await _store.WriteRecordAsync(NumberRecord, $"{kept.Newest} {kept.Before ?? "-"} {kept.MadeAt:O}", cancellationToken).ConfigureAwait(false);
        }
        return _numbers = kept;
    }

    private static Numbers? ReadNumbers(string? record)
        => record?.Split(' ') is [{ Length: 32 } newest, var before, var made]
            && DateTimeOffset.TryParse(made, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var madeAt)
            ? new Numbers(newest, before == "-" ? null : before, madeAt) : null;

    // Whether the token was signed after eve made its number, and the number to sign next. One not known here is looked for once more in the store,
    // since another copy of the function app may have made it.
    private async Task<(bool Fresh, string Next)> CheckNumberAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? signed = body[SignedNumberField]?.GetValue<string>();
        var numbers = await NumbersAsync(readAgain: false, cancellationToken).ConfigureAwait(false);
        if (!Holds(numbers))
            numbers = await NumbersAsync(readAgain: true, cancellationToken).ConfigureAwait(false);
        return (Holds(numbers), numbers.Newest);

        bool Holds(Numbers known) => !string.IsNullOrEmpty(signed) && (signed == known.Newest || signed == known.Before);
    }

    // The door for Hearth's other routes: no refusal when it is not stopped and the token holds a fresh number, else what is answered in its
    // place; the number to sign next either way.
    public async Task<(JsonObject? Refusal, string Number)> AdmitAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (fresh, number) = await CheckNumberAsync(body, cancellationToken).ConfigureAwait(false);
        if (await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false) is not null)
            return (new JsonObject { [StoppedField] = true, [NumberField] = number, ["message"] = "Hearth is stopped, so it is given nothing" }, number);
        return fresh ? (null, number) : (new JsonObject { [NumberField] = number, ["message"] = $"Sign {NumberField} into the token and ask again" }, number);
    }

    // Private, run by Hearth's service through the gateway's device route: the oldest request still wanted, or none; a stale one is cleared on the
    // way. While Hearth is stopped it is handed none, and its call is still kept, so eve can say it is there. A token signed ahead of time holds
    // no number of eve's, so it is handed nothing and counts as no call; it still hears a stop, and the number a real Hearth needs to sign.
    public async Task<JsonNode?> TakeAsync(JsonObject body, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        var (fresh, number) = await CheckNumberAsync(body, cancellationToken).ConfigureAwait(false);
        string? lastCalled = await _store.ReadRecordAsync(LastCalledRecord, cancellationToken).ConfigureAwait(false);
        if (fresh && (lastCalled is null || !CalledWithin(lastCalled, now, CallKept)))
            await _store.WriteRecordAsync(LastCalledRecord, now.ToString("O"), cancellationToken).ConfigureAwait(false);
        if (await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false) is not null)
            return new JsonObject { [WorkField] = null, [StoppedField] = true, [NumberField] = number };
        if (!fresh)
            return new JsonObject { [WorkField] = null, [NumberField] = number };

        foreach (var (id, request, written) in await _store.ListRequestsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!IsRequestId(id) || now - written > RequestLife)
            {
                await _store.DeleteRequestAsync(id, cancellationToken).ConfigureAwait(false);
                continue;
            }
            return new JsonObject { [WorkField] = JsonNode.Parse(request), [NumberField] = number };
        }
        return new JsonObject { [WorkField] = null, [NumberField] = number };
    }

    // Private, run by Hearth's service through the gateway's device route: its answer to one request, kept for the asker; an id eve never made is refused, and
    // so is an answer whose token holds no number of eve's.
    public async Task<JsonNode?> CompleteAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? id = body[IdField]?.GetValue<string>();
        if (!IsRequestId(id))
            throw new ArgumentException($"{IdField} is the request's id as {TakeFunctionName} gave it: 32 hexadecimal digits.");
        JsonNode answer = body[AnswerField] ?? throw new ArgumentException($"{AnswerField} is what Hearth found.");
        // An answer to work taken before the stop is not heard either.
        if (await _store.ReadRecordAsync(StoppedRecord, cancellationToken).ConfigureAwait(false) is not null)
            return new JsonObject { ["kept"] = null, [StoppedField] = true };
        if (await CheckNumberAsync(body, cancellationToken).ConfigureAwait(false) is { Fresh: false } stale)
            return new JsonObject { ["kept"] = null, [NumberField] = stale.Next };

        // The request goes when its asker does, and an answer kept for nobody is never taken away; so it is looked for again once the answer is there.
        async Task<bool> StillAskedAsync() => (await _store.ListRequestsAsync(cancellationToken).ConfigureAwait(false)).Any(request => request.Id == id);
        if (!await StillAskedAsync().ConfigureAwait(false))
            return new JsonObject { ["kept"] = null };

        await _store.WriteAnswerAsync(id!, answer.ToJsonString(), cancellationToken).ConfigureAwait(false);
        if (!await StillAskedAsync().ConfigureAwait(false))
        {
            await _store.TakeAnswerAsync(id!, CancellationToken.None).ConfigureAwait(false);
            return new JsonObject { ["kept"] = null };
        }
        await _store.DeleteRequestAsync(id!, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["kept"] = id };
    }

    // An id is the request's own GUID, so nothing Hearth sends can name another record or a path.
    public static bool IsRequestId(string? id)
        => id is { Length: 32 } && Guid.TryParseExact(id, "N", out _) && id == id.ToLowerInvariant();

    private static JsonNode? ParseOrText(string answer)
    {
        try { return JsonNode.Parse(answer); }
        catch (System.Text.Json.JsonException) { return JsonValue.Create(answer); }
    }
}
