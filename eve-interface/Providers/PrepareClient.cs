using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

namespace maas.Providers;

// The one client both channels use for the Prepare function; each call is short, so waiting for a start is this side polling.
// eve-documentation/DECISIONS.md#decision-what-every-channel-does-runs-once-in-the-function-app
public sealed class PrepareClient
{
    public const string FunctionName = "prepare_conversation";

    // One call reads ARM and warms the worker; long enough for a cold worker, well under the host's HTTP limit.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    // A start is usually done in minutes; past this something else is wrong and a person has to look.
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(20);

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;

    public PrepareClient(
        string invokeUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(invokeUri))
            throw new ArgumentException("An invoke URI is required.", nameof(invokeUri));

        InvokeUri = invokeUri;
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = timeout ?? DefaultTimeout;
    }

    public string InvokeUri { get; }

    public static string BuildFunctionAppInvokeUri(string host)
        => FunctionAppRoutes.InvokeUri(host, FunctionAppRoutes.PrepareItem, FunctionName);

    // The Prepare route on the same function app as another invoke route, so a channel that knows one route needs no new setting.
    public static string InvokeUriBeside(string siblingInvokeUri)
    {
        if (!Uri.TryCreate(siblingInvokeUri, UriKind.Absolute, out var sibling))
            throw new ArgumentException($"Not an absolute invoke route: {siblingInvokeUri}", nameof(siblingInvokeUri));

        return BuildFunctionAppInvokeUri(sibling.Host);
    }

    // What one call came back with: a report, or why not, and whether the route refused outright rather than failing to answer.
    public sealed record Attempt(PrepareReport? Report, string? Failure, bool Refused, long SignInMs);

    // One call. Never throws but on cancellation: a failed call is a reason, and the caller decides whether to ask again.
    public async Task<Attempt> PrepareOnceAsync(CancellationToken cancellationToken)
    {
        var signIn = Stopwatch.StartNew();
        try
        {
            string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);
            signIn.Stop();

            using var request = FunctionAppRoutes.InvokeRequest(InvokeUri, "{}", token);

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            int status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
                return new Attempt(null, RefusalSentence(status, FunctionAppRoutes.FailureText(response, body, token)), IsRefusal(status), signIn.ElapsedMilliseconds);

            return Read(body) is { } report
                ? new Attempt(report, null, false, signIn.ElapsedMilliseconds)
                : new Attempt(null, $"the Prepare function did not run: {Truncate(body)}", false, signIn.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new Attempt(null, FailureChain.Describe(ex), false, signIn.ElapsedMilliseconds);
        }
    }

    // Reads the invoke envelope around the function's report; null when it did not succeed or carries no report.
    public static PrepareReport? Read(string body)
    {
        try
        {
            var root = JsonNode.Parse(body) as JsonObject;
            string? status = root?["status"] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
            return string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase) ? PrepareReport.Read(root!["output"]) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public enum Next
    {
        Ready,
        Failed,
        PollAgain,
        GiveUp
    }

    // A 4xx other than a timeout or throttle is an answer, not a cold worker: a route that is not deployed or not allowed stays that way.
    public static bool IsRefusal(int status) => status is >= 400 and < 500 and not 408 and not 429;

    // The polling decision, pure so every case is tested: a failed call is asked again until the bound, since a cold worker is not a verdict.
    public static Next Decide(Attempt attempt, TimeSpan elapsed, TimeSpan giveUpAfter)
    {
        var report = attempt.Report;

        if (report is { Ready: true })
            return Next.Ready;

        if (report is { BlockingFailed: true } || attempt.Refused)
            return Next.Failed;

        return elapsed >= giveUpAfter ? Next.GiveUp : Next.PollAgain;
    }

    // Prepare's blocking item: calls until every blocking step is ready, saying each status, and is silent when the first answer is ready.
    public async Task<PrepareConversationOutcome> PrepareUntilReadyAsync(
        Action<string>? report,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null,
        TimeSpan? giveUpAfter = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<TimeSpan>? elapsed = null,
        Func<DateTimeOffset>? wallClock = null)
    {
        Action<string> say = report ?? (static _ => { });
        Func<TimeSpan, CancellationToken, Task> wait = delay ?? (static (span, token) => Task.Delay(span, token));
        var clock = Stopwatch.StartNew();
        Func<TimeSpan> now = elapsed ?? (() => clock.Elapsed);
        Func<DateTimeOffset> answeredNow = wallClock ?? (static () => DateTimeOffset.UtcNow);
        TimeSpan bound = giveUpAfter ?? GiveUpAfter;
        long? firstSignInMs = null;
        bool spoke = false;
        string status = PrepareStatusText.AskingLine;
        DateTimeOffset? answeredAt = null;

        while (true)
        {
            var attempt = await PrepareOnceAsync(cancellationToken).ConfigureAwait(false);
            var prepared = attempt.Report;
            string? failure = attempt.Failure;
            firstSignInMs ??= attempt.SignInMs;

            if (prepared is not null)
            {
                status = PrepareStatusText.StatusOf(prepared);
                answeredAt = answeredNow();
            }

            switch (Decide(attempt, now(), bound))
            {
                case Next.Ready:
                    if (spoke)
                        say(PrepareStatusText.RunningLine);
                    return new PrepareConversationOutcome(true, firstSignInMs, prepared!.TotalMs, prepared.Describe());

                case Next.Failed:
                    return new PrepareConversationOutcome(false, firstSignInMs, prepared?.TotalMs,
                        prepared?.FirstUnreadyBlocking?.Detail ?? failure ?? "the Prepare function refused the call");

                case Next.GiveUp:
                    string state = prepared?.FirstUnreadyBlocking?.Detail ?? failure ?? "no answer";
                    return new PrepareConversationOutcome(false, firstSignInMs, prepared?.TotalMs,
                        $"still not ready after {bound.TotalMinutes:0} minutes ({state}). Check the cluster in the Azure portal.");
            }

            say(PrepareStatusText.Polled(status, answeredAt, retrying: prepared is null));
            spoke = true;
            await wait(pollInterval ?? PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    // What a person can act on; the raw answer and token claims stay in the log through the caller's detail.
    public static string RefusalSentence(int status, string detail)
        => status == 404
            ? "The Prepare function is not deployed yet. Run Deploy All, which publishes it."
            : $"The Prepare function answered {status}: {Truncate(detail)}";

    private static string Truncate(string? text)
        => string.IsNullOrEmpty(text) ? "(empty)" : text.Length <= 300 ? text : text[..300] + "...";
}
