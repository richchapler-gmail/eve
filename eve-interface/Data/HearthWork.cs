using System;
using System.Collections.Generic;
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
}

// Eve Remote's way in: eve writes a request, Hearth's service, which only calls out, takes it and sends back its answer, so nothing on
// Hearth listens. `decision-a-device-proves-itself-with-a-token-signed-by-its-tpm-key`
public sealed class HearthWork
{
    public const string GetStatusFunctionName = "get_hearth_status";
    public const string TakeFunctionName = "take_hearth_work";
    public const string CompleteFunctionName = "complete_hearth_work";
    public const string ContainerName = "hearth-work";
    public const string StatusJob = "status";
    public const string IdField = "id";
    public const string JobField = "job";
    public const string AskedAtField = "askedAt";
    public const string AnswerField = "answer";
    public const string WorkField = "work";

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
    public static readonly TimeSpan RequestLife = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan AnswerCheck = TimeSpan.FromSeconds(1);

    private readonly IHearthWorkStore _store;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public HearthWork(IHearthWorkStore store, Func<DateTimeOffset> now, Func<TimeSpan, CancellationToken, Task> delay)
    {
        _store = store;
        _now = now;
        _delay = delay;
    }

    // MCP tool: get_hearth_status asks Hearth how it is and waits for its answer, or says plainly that it did not come.
    public async Task<JsonNode?> GetStatusAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset asked = _now();
        var request = new JsonObject { [IdField] = id, [JobField] = StatusJob, [AskedAtField] = asked.ToString("O") };
        await _store.WriteRequestAsync(id, request.ToJsonString(), cancellationToken).ConfigureAwait(false);

        while (_now() - asked < AnswerWait)
        {
            if (await _store.TakeAnswerAsync(id, cancellationToken).ConfigureAwait(false) is { } answer)
                return new JsonObject { ["answered"] = true, ["askedAt"] = asked.ToString("O"), [AnswerField] = ParseOrText(answer) };
            await _delay(AnswerCheck, cancellationToken).ConfigureAwait(false);
        }

        // Left for Hearth would be answered to no one, so the request goes with the wait.
        await _store.DeleteRequestAsync(id, cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["answered"] = false,
            ["askedAt"] = asked.ToString("O"),
            ["reason"] = $"Hearth did not answer in {AnswerWait.TotalSeconds:0} seconds: it may be off, asleep or offline, or its service not yet calling in",
        };
    }

    // Private, run by Hearth's service through the gateway's device route: the oldest request still wanted, or none; a stale one is cleared on the way.
    public async Task<JsonNode?> TakeAsync(JsonObject body, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        foreach (var (id, request, written) in await _store.ListRequestsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!IsRequestId(id) || now - written > RequestLife)
            {
                await _store.DeleteRequestAsync(id, cancellationToken).ConfigureAwait(false);
                continue;
            }
            return new JsonObject { [WorkField] = JsonNode.Parse(request) };
        }
        return new JsonObject { [WorkField] = null };
    }

    // Private, run by Hearth's service through the gateway's device route: its answer to one request, kept for the asker; an id eve never made is refused.
    public async Task<JsonNode?> CompleteAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? id = body[IdField]?.GetValue<string>();
        if (!IsRequestId(id))
            throw new ArgumentException($"{IdField} is the request's id as {TakeFunctionName} gave it: 32 hexadecimal digits.");
        JsonNode answer = body[AnswerField] ?? throw new ArgumentException($"{AnswerField} is what Hearth found.");

        await _store.WriteAnswerAsync(id!, answer.ToJsonString(), cancellationToken).ConfigureAwait(false);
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
