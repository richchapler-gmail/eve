using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// One invoke, end to end and free of the Functions host: the caller check, the body read, the work and the invoke envelope.
// The envelope's shape is what the desktop's parsers read: decision-eve-runs-without-fabric.
public static class AnswerInvoke
{
    // Where a refused caller or a failed function is written as a Logs row; ILogger alone reaches no table the owner reads. Here rather
    // than in AnswerHttpInvoke, so the trial path, which compiles into eve-tests without the Functions host, can log to it.
    public static maas.Diagnostics.AppLog? FailureLog { get; set; }

    // Cancelled once the function app is stopping, which cancels every call as a caller leaving does; work a restart cut is still a failure.
    public static CancellationToken Stopping { get; set; }

    private static bool CallerLeft(CancellationToken call) => call.IsCancellationRequested && !Stopping.IsCancellationRequested;

    public static Task<InvokeAnswer> RunAsync(
        string? principalHeader,
        string? requiredRole,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonObject>> work,
        CancellationToken cancellationToken)
        => RunAsync(principalHeader, requiredRole, null, null, bodyText, work, cancellationToken);

    // forwardedUser and forwardedChannel are the gateway's Eve-User and Eve-Channel headers; the body the work receives names whose memory as NameAskingUser decides, not as it was sent.
    public static Task<InvokeAnswer> RunAsync(
        string? principalHeader,
        string? requiredRole,
        string? forwardedUser,
        string? forwardedChannel,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonObject>> work,
        CancellationToken cancellationToken)
        => RunNodeAsync(principalHeader, requiredRole, forwardedUser, forwardedChannel, bodyText, async (body, token) => await work(body, token).ConfigureAwait(false), cancellationToken);

    // The same, for a function whose answer is not always an object, as enrich_prompt's few lines of text to an MCP client.
    // ownRowsOnly refuses a gateway call that names anyone else, rather than going on with the caller's own rows as ScopeBody does.
    public static async Task<InvokeAnswer> RunNodeAsync(
        string? principalHeader,
        string? requiredRole,
        string? forwardedUser,
        string? forwardedChannel,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken,
        bool ownRowsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(work);

        var caller = CheckCaller.Run(principalHeader, requiredRole);
        if (!caller.Allowed)
            return new InvokeAnswer(401, InvokeEnvelope.Refused(caller.Reason), null);

        var asking = NameAskingUser.Run(caller, forwardedUser, forwardedChannel);
        if (asking.IsNoOne)
            return new InvokeAnswer(401, InvokeEnvelope.Refused(AskingUser.NoOneReason), null);

        try
        {
            var sent = ReadBody(bodyText);
            if (ownRowsOnly && NameAskingUser.NamesAnother(sent, asking) is { } refusal)
                return new InvokeAnswer(403, InvokeEnvelope.Refused(refusal), null);
            var body = NameAskingUser.ScopeBody(sent, asking);
            var output = await work(body, cancellationToken).ConfigureAwait(false);
            return new InvokeAnswer(200, InvokeEnvelope.Succeeded(output), null);
        }
        catch (maas.Data.RefusedInputException refused)
        {
            return new InvokeAnswer(InvokeAnswer.InputRefused, InvokeEnvelope.Refused(refused.Message, InvokeEnvelope.InputRefusedCode), null);
        }
        catch (OperationCanceledException exception) when (CallerLeft(cancellationToken))
        {
            return new InvokeAnswer(InvokeAnswer.CallerLeft, InvokeEnvelope.Failed(exception), null);
        }
        catch (Exception exception)
        {
            return new InvokeAnswer(500, InvokeEnvelope.Failed(exception), exception);
        }
    }

    // The same, for a function only an admin or eve herself may run: the admin check comes after the caller check and before any work.
    public static Task<InvokeAnswer> RunAdminAsync(
        string? principalHeader,
        string? requiredRole,
        string? forwardedUser,
        string? forwardedChannel,
        string? forwardedAdmin,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken,
        bool ownRowsOnly = false)
    {
        var admin = CheckAdmin.Run(CheckCaller.Run(principalHeader, requiredRole), forwardedUser, forwardedChannel, forwardedAdmin);
        return admin.Allowed
            ? RunNodeAsync(principalHeader, requiredRole, forwardedUser, forwardedChannel, bodyText, work, cancellationToken, ownRowsOnly)
            : Task.FromResult(new InvokeAnswer(403, InvokeEnvelope.Refused(admin.Reason), null));
    }

    // The same, for a call the gateway says is a developer's, a tester's or a manager's: what it may ask is AgentAccess' to say, whoever else may call the function.
    public static async Task<InvokeAnswer> RunAgentAsync(
        string? principalHeader,
        string? requiredRole,
        string? forwardedUser,
        string? forwardedChannel,
        string agent,
        string functionName,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken)
    {
        var caller = CheckCaller.Run(principalHeader, requiredRole);
        if (caller.Allowed && (caller.PersonId is not null || string.IsNullOrWhiteSpace(forwardedUser)))
            return new InvokeAnswer(403, InvokeEnvelope.Refused(NotThroughTheGatewayReason), null);
        string? refusal = null;
        var answer = await RunNodeAsync(principalHeader, requiredRole, forwardedUser, forwardedChannel, bodyText, async (body, token) =>
        {
            refusal = AgentAccess.Refusal(agent, functionName, body);
            if (refusal is not null)
                return null;
            body[AgentAccess.AgentField] = maas.Data.AgentNames.Current(agent);
            return await work(body, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return refusal is null ? answer : new InvokeAnswer(403, InvokeEnvelope.Refused(refusal), null);
    }

    public const string NotThroughTheGatewayReason = "Only the gateway says who a developer, a tester or a manager is, and it names the account that signed in.";

    // The same, for an action only a press on eve's web page starts: a chat's call is kept as an ask by ask, or refused where there is none.
    public static Task<InvokeAnswer> RunPageAsync(
        string? principalHeader,
        string? requiredRole,
        string? forwardedUser,
        string? forwardedChannel,
        string? forwardedAdmin,
        string? signedInFrom,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        Func<JsonObject, CancellationToken, Task<JsonNode?>>? ask,
        CancellationToken cancellationToken,
        bool ownRowsOnly = false,
        Func<string?>? gatewayOnly = null,
        bool namedOnly = false)
    {
        // The owner's own pictures are nobody's but a person's at the page, and only the gateway's word names one; every other identity is refused as a chat is.
        bool chat = CheckAdmin.ComesFromAChat(forwardedUser, forwardedChannel, signedInFrom) || (gatewayOnly is not null
            && (string.IsNullOrWhiteSpace(forwardedUser) || !CheckCaller.IsIdentity(principalHeader, gatewayOnly(), requiredRole ?? "")))
            // Eve's own identity, which names no one, is let past where a press is asked for, but not where only the owner's own will do.
            || (namedOnly && string.IsNullOrWhiteSpace(forwardedUser));
        if (chat && ask is null && CheckCaller.Run(principalHeader, requiredRole).Allowed)
            return Task.FromResult(new InvokeAnswer(403, InvokeEnvelope.Refused(OnlyFromThePageReason), null));
        return RunAdminAsync(principalHeader, requiredRole, forwardedUser, forwardedChannel, forwardedAdmin, bodyText, chat && ask is not null ? ask : work, cancellationToken, ownRowsOnly);
    }

    public const string OnlyFromThePageReason = "Only a press on eve's web page may do this, never a chat or a developer; what waits is on its Dashboard, under Pending Approval.";

    // The same, for a function only a person signed in as themselves may run, about themselves alone: every chat and developer comes through the
    // gateway, whose identity names nobody here. The id is the token's, and one written in the body is taken away.
    public static async Task<InvokeAnswer> RunPersonAsync(
        string? principalHeader,
        string? requiredRole,
        string? bodyText,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken)
    {
        var caller = CheckCaller.Run(principalHeader, requiredRole);
        if (!caller.Allowed)
            return new InvokeAnswer(401, InvokeEnvelope.Refused(caller.Reason), null);
        if (caller.PersonId is not { } person)
            return new InvokeAnswer(403, InvokeEnvelope.Refused(NotAPersonReason), null);

        try
        {
            var body = NameAskingUser.ScopeBody(ReadBody(bodyText), new AskingUser(person, MayNameAnyone: false));
            return new InvokeAnswer(200, InvokeEnvelope.Succeeded(await work(body, cancellationToken).ConfigureAwait(false)), null);
        }
        catch (OperationCanceledException exception) when (CallerLeft(cancellationToken))
        {
            return new InvokeAnswer(InvokeAnswer.CallerLeft, InvokeEnvelope.Failed(exception), null);
        }
        catch (Exception exception)
        {
            return new InvokeAnswer(500, InvokeEnvelope.Failed(exception), exception);
        }
    }

    public const string NotAPersonReason = "Only a person signed in as themselves may call this; a chat or a developer comes through the gateway.";

    // A knock sends {} and a fingerprint check may send nothing; both mean no parameters.
    public static JsonObject ReadBody(string? bodyText)
    {
        if (string.IsNullOrWhiteSpace(bodyText))
            return new JsonObject();

        return JsonNode.Parse(bodyText) as JsonObject
            ?? throw new JsonException("The request body was not a JSON object, so no parameter could be read from it.");
    }
}

public sealed record InvokeAnswer(int StatusCode, JsonObject Envelope, Exception? Fault)
{
    // The caller let go before the answer, as when a page is closed on it; nothing in the work failed, and nobody is there to read this.
    public const int CallerLeft = 499;

    // What the caller sent was turned away before any work, so it is the caller's to mend and no failure of eve's.
    public const int InputRefused = 400;
}

// The three envelopes an invoke can answer with.
public static class InvokeEnvelope
{
    public const string SucceededStatus = "Succeeded";
    public const string FailedStatus = "Failed";
    public const string InputRefusedCode = "InvalidInput";

    public static JsonObject Succeeded(JsonNode? output) => new()
    {
        ["status"] = SucceededStatus,
        ["output"] = output,
        ["errors"] = new JsonArray(),
    };

    // A stopped cluster answers every caller with the one sentence that says so, never the socket's words; Logs keep the exception.
    public static JsonObject Failed(Exception exception)
    {
        string type = exception.GetType().Name;
        string message = exception.Message;
        string said = maas.Diagnostics.DataExplorerStoppedFailure.Matches(exception) ? maas.Diagnostics.DataExplorerStoppedFailure.Sentence : $"{type}: {message}";

        return new JsonObject
        {
            ["status"] = FailedStatus,
            ["output"] = null,
            ["errors"] = new JsonArray(new JsonObject
            {
                ["errorCode"] = "InternalError",
                ["message"] = said,
                ["properties"] = new JsonObject
                {
                    ["error_type"] = type,
                    ["error_message"] = message,
                },
            }),
        };
    }

    public static JsonObject Refused(string reason, string code = "Unauthorized") => new()
    {
        ["status"] = FailedStatus,
        ["output"] = null,
        ["errors"] = new JsonArray(new JsonObject
        {
            ["errorCode"] = code,
            ["message"] = reason,
        }),
    };
}

// The streamed invoke's wire: one JSON object per line, {"text": …} for each piece as the model writes it, then {"done": envelope}
// with the same envelope a whole invoke answers with, so a reader of the last line reads what it always read.
public static class InvokeStreamLines
{
    public const string TextName = "text";
    public const string DoneName = "done";
    public const string ContentType = "application/x-ndjson; charset=utf-8";

    public static string Text(string piece) => new JsonObject { [TextName] = piece }.ToJsonString() + "\n";

    public static string Done(JsonObject envelope) => new JsonObject { [DoneName] = envelope.DeepClone() }.ToJsonString() + "\n";
}

// The Logs line for a function that refused its caller or failed: "evaluate-run-step failed: InvalidOperationException: …".
public static class FunctionFailureLine
{
    // Left out: reading Logs, which would write to them on every read; Hearth asking for work, which is a timer's; the web page asking what waits at every look; and enrich_prompt, which writes its own time.
    private static readonly string[] NotNarrated =
        [maas.Data.LogQuery.ReadLogsFunctionName, maas.Data.LogsPage.FunctionName, maas.Data.HearthWork.TakeFunctionName, maas.Data.OwnerPress.ListFunctionName, maas.Providers.EnrichClient.FunctionName];

    // A call that answered, with how long it took, so Logs shows how often a function works and not only its failures.
    public static string? Answered(string functionName, TimeSpan elapsed)
        => NotNarrated.Contains(functionName, StringComparer.Ordinal) ? null : $"{maas.Data.QuietJobs.AnsweredLine(functionName)}{elapsed.TotalMilliseconds:0} ms";

    public static string CallerLeft(string functionName, TimeSpan elapsed)
        => $"{maas.Data.QuietJobs.CutOffLine(functionName)}{elapsed.TotalMilliseconds:0} ms, before it answered: its caller left";

    public static string For(string functionName, string what, Exception? fault, string? reason = null)
        => fault is null
            ? $"{functionName} {what}: {reason}".TrimEnd(' ', ':')
            : $"{functionName} {what}: {fault.GetType().Name}: {maas.Diagnostics.FailureChain.Describe(fault)}";
}
