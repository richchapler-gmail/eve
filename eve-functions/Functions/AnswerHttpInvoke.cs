using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using maas.Data;
using maas.Diagnostics;
using maas.Providers;

namespace maas.Functions;

// The ASP.NET Core edge of an invoke: reads the header and body, hands them to AnswerInvoke, and writes its envelope.
// Kept apart from AnswerInvoke so everything that decides an answer compiles into eve-tests without the Functions host.
public static class AnswerHttpInvoke
{
    public static Task<IActionResult> RunAsync(
        HttpRequest request,
        FunctionSettings settings,
        ILogger log,
        string functionName,
        Func<JsonObject, CancellationToken, Task<JsonObject>> work,
        CancellationToken cancellationToken)
        => RunNodeAsync(request, settings, log, functionName, async (body, token) => await work(body, token).ConfigureAwait(false), cancellationToken, adminOnly: false);

    // The same, for a function whose answer is not always an object. adminOnly has no default, so every MCP tool's route says who it answers.
    public static Task<IActionResult> RunNodeAsync(
        HttpRequest request,
        FunctionSettings settings,
        ILogger log,
        string functionName,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken,
        bool adminOnly,
        bool ownRowsOnly = false)
        => RunCheckedAsync(request, log, functionName, (principal, forwardedUser, forwardedChannel, bodyText) => Agent(request) is { } agent
            ? AnswerInvoke.RunAgentAsync(principal, settings.CallerRole, forwardedUser, forwardedChannel, agent, functionName, bodyText, work, cancellationToken)
            : adminOnly
            ? AnswerInvoke.RunAdminAsync(principal, settings.CallerRole, forwardedUser, forwardedChannel, request.Headers[TranscribeClient.AdminHeader].ToString(), bodyText, work, cancellationToken, ownRowsOnly)
            : AnswerInvoke.RunNodeAsync(principal, settings.CallerRole, forwardedUser, forwardedChannel, bodyText, work, cancellationToken, ownRowsOnly), cancellationToken);

    // The same, for one of the few actions only a press on eve's web page starts; a chat's call becomes an ask, or is refused where none is given.
    public static Task<IActionResult> RunPageAsync(
        HttpRequest request,
        FunctionSettings settings,
        ILogger log,
        string functionName,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        Func<JsonObject, CancellationToken, Task<JsonNode?>>? ask,
        CancellationToken cancellationToken,
        bool ownRowsOnly = false,
        Func<string?>? gatewayOnly = null,
        bool namedOnly = false)
        => RunCheckedAsync(request, log, functionName, (principal, forwardedUser, forwardedChannel, bodyText) => Agent(request) is { } agent
            ? AnswerInvoke.RunAgentAsync(principal, settings.CallerRole, forwardedUser, forwardedChannel, agent, functionName, bodyText, work, cancellationToken)
            : AnswerInvoke.RunPageAsync(principal, settings.CallerRole, forwardedUser, forwardedChannel,
            request.Headers[TranscribeClient.AdminHeader].ToString(), request.Headers[OwnerPress.SignedInFromHeader].ToString(), bodyText, work, ask, cancellationToken, ownRowsOnly, gatewayOnly, namedOnly), cancellationToken);

    // One of OwnerPress' actions: run from the page, asked for from a chat. An erase that names anyone else is refused before it is kept or run.
    public static Task<IActionResult> RunPressedAsync(HttpRequest request, FunctionSettings settings, ILogger log, OwnerPress press, string action, CancellationToken cancellationToken)
        => RunPageAsync(request, settings, log, action, press.WorkOf(action), (body, token) => press.AskAsync(action, body, token), cancellationToken,
            ownRowsOnly: action == maas.Purge.PurgeRecordedData.ToolName);

    // The same, for a function only a person signed in as themselves may run.
    public static Task<IActionResult> RunPersonAsync(
        HttpRequest request,
        FunctionSettings settings,
        ILogger log,
        string functionName,
        Func<JsonObject, CancellationToken, Task<JsonNode?>> work,
        CancellationToken cancellationToken)
        => RunCheckedAsync(request, log, functionName, (principal, _, _, bodyText) => AnswerInvoke.RunPersonAsync(principal, settings.CallerRole, bodyText, work, cancellationToken), cancellationToken);

    // The developer, tester or manager the gateway says is calling; sent by anybody who did not come through it, the call is refused.
    private static string? Agent(HttpRequest request)
        => request.Headers[TranscribeClient.AgentHeader].ToString().Trim() is { Length: > 0 } agent ? agent : null;

    // The body read, the answer asked for after the caller check it names, and its refusal, fault or time written to Logs.
    private static async Task<IActionResult> RunCheckedAsync(
        HttpRequest request,
        ILogger log,
        string functionName,
        Func<string, string, string, string, Task<InvokeAnswer>> answerAsync,
        CancellationToken cancellationToken)
    {
        string principal = request.Headers[CheckCaller.PrincipalHeader].ToString();
        using var source = AppLog.From(request.Headers[FunctionAppRoutes.SourceHeader].ToString());

        string bodyText;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
            bodyText = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        string forwardedUser = request.Headers[TranscribeClient.UserHeader].ToString();
        string forwardedChannel = request.Headers[TranscribeClient.ChannelHeader].ToString();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var answer = await answerAsync(principal, forwardedUser, forwardedChannel, bodyText).ConfigureAwait(false);

        if (answer.StatusCode is 401 or 403 or InvokeAnswer.InputRefused)
        {
            string? reason = answer.Envelope["errors"]?[0]?["message"]?.ToString();
            string what = answer.StatusCode == InvokeAnswer.InputRefused ? "refused its input" : "refused a caller";
            log.LogWarning("{Function} {What}: {Reason}", functionName, what, reason);
            AnswerInvoke.FailureLog?.Warn(FunctionFailureLine.For(functionName, what, null, reason), LogTypes.Function);
        }
        else if (answer.StatusCode == InvokeAnswer.CallerLeft)
            AnswerInvoke.FailureLog?.Info(FunctionFailureLine.CallerLeft(functionName, clock.Elapsed), LogTypes.Function);
        else if (answer.Fault is not null)
        {
            log.LogError(answer.Fault, "{Function} failed.", functionName);
            AnswerInvoke.FailureLog?.Error(FunctionFailureLine.For(functionName, maas.Data.QuietJobs.FailedWord, answer.Fault), LogTypes.Function);
        }
        else if (FunctionFailureLine.Answered(functionName, clock.Elapsed) is { } answered)
            AnswerInvoke.FailureLog?.Info(answered, LogTypes.Function);

        return new ContentResult
        {
            StatusCode = answer.StatusCode,
            ContentType = "application/json; charset=utf-8",
            Content = answer.Envelope.ToJsonString(),
        };
    }

    // A streamed invoke: the same caller check and body read, then each piece written and flushed as the work hands it on,
    // and the envelope a whole invoke would have answered with as the last line. A refused caller gets the whole 401, as RunAsync gives it.
    public static async Task<IActionResult> StreamAsync(
        HttpRequest request,
        FunctionSettings settings,
        ILogger log,
        string functionName,
        Func<JsonObject, Func<string, CancellationToken, Task>, CancellationToken, Task<JsonObject>> work,
        CancellationToken cancellationToken)
    {
        string principal = request.Headers[CheckCaller.PrincipalHeader].ToString();
        using var source = AppLog.From(request.Headers[FunctionAppRoutes.SourceHeader].ToString());
        var caller = CheckCaller.Run(principal, settings.CallerRole);
        var asking = caller.Allowed
            ? NameAskingUser.Run(caller, request.Headers[TranscribeClient.UserHeader].ToString(), request.Headers[TranscribeClient.ChannelHeader].ToString())
            : null;
        string? refusal = !caller.Allowed ? caller.Reason : asking!.IsNoOne ? AskingUser.NoOneReason : null;

        if (refusal is not null)
        {
            log.LogWarning("{Function} refused a caller: {Reason}", functionName, refusal);
            AnswerInvoke.FailureLog?.Warn(FunctionFailureLine.For(functionName, "refused a caller", null, refusal), LogTypes.Function);
            return new ContentResult
            {
                StatusCode = 401,
                ContentType = "application/json; charset=utf-8",
                Content = InvokeEnvelope.Refused(refusal).ToJsonString(),
            };
        }

        string bodyText;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
            bodyText = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        var response = request.HttpContext.Response;
        response.StatusCode = 200;
        response.ContentType = InvokeStreamLines.ContentType;

        // Without this the host may hold the pieces until the end, which is the whole answer again, later.
        request.HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await response.StartAsync(cancellationToken).ConfigureAwait(false);

        JsonObject envelope;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var output = await work(
                NameAskingUser.ScopeBody(AnswerInvoke.ReadBody(bodyText), asking!),
                async (piece, token) =>
                {
                    await response.WriteAsync(InvokeStreamLines.Text(piece), token).ConfigureAwait(false);
                    await response.Body.FlushAsync(token).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            envelope = InvokeEnvelope.Succeeded(output);
            if (FunctionFailureLine.Answered(functionName, clock.Elapsed) is { } answered)
                AnswerInvoke.FailureLog?.Info(answered, LogTypes.Function);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            log.LogError(exception, "{Function} failed.", functionName);
            AnswerInvoke.FailureLog?.Error(FunctionFailureLine.For(functionName, maas.Data.QuietJobs.FailedWord, exception), LogTypes.Function);
            envelope = InvokeEnvelope.Failed(exception);
        }

        await response.WriteAsync(InvokeStreamLines.Done(envelope), cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
        return new EmptyResult();
    }
}
