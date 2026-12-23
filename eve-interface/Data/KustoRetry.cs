using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// Which statuses are transient is a fact about the service, so it lives here; the explicit list includes 500 and excludes the permanent 501 and 505.
// Wait and attempt count are the caller's latency budget and stay named profiles: eve-documentation/DECISIONS.md#platform-kusto-clients-clone-rows-and-retry-only-transient-statuses.
public static class KustoRetry
{
    public static bool IsTransient(HttpStatusCode statusCode)
        => statusCode switch
        {
            // The request did not complete in time. Transient by definition.
            HttpStatusCode.RequestTimeout => true,

            // Throttled. The whole point of the status is that a later attempt may succeed.
            HttpStatusCode.TooManyRequests => true,

            // Kusto's service-side failure, and retryable.
            HttpStatusCode.InternalServerError => true,

            // Gateway and availability failures in front of, or inside, the cluster.
            HttpStatusCode.BadGateway => true,
            HttpStatusCode.ServiceUnavailable => true,
            HttpStatusCode.GatewayTimeout => true,

            // Everything else, including the rest of 5xx. 501 and 505 are permanent, and a 4xx
            // other than 408 or 429 says the request itself was wrong.
            _ => false
        };

    // ---- the one retry loop ------------------------------------------------------------------------

    // Takes a factory rather than a request, because a request cannot be sent twice and callers differ on what is rebuilt per attempt.
    // Returns the last failed response rather than throwing so exhausted retries stay visible; a transport failure is retried too and the last attempt still throws.
    public static Task<HttpResponseMessage> SendAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        KustoRetryPolicy policy,
        Action<int, HttpStatusCode, TimeSpan>? onRetry = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CancellationToken cancellationToken = default)
        => SendAsync(send, static response => response.StatusCode, policy, static response => response.Dispose(), onRetry, delay, cancellationToken);

    // The same loop over any answer that carries a status, so the function app's own client retries a read by this rule and no other.
    public static async Task<TAnswer> SendAsync<TAnswer>(
        Func<CancellationToken, Task<TAnswer>> send,
        Func<TAnswer, HttpStatusCode> statusOf,
        KustoRetryPolicy policy,
        Action<TAnswer>? discard = null,
        Action<int, HttpStatusCode, TimeSpan>? onRetry = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(statusOf);
        ArgumentNullException.ThrowIfNull(policy);

        delay ??= static (wait, token) => Task.Delay(wait, token);

        for (int attempt = 1; ; attempt++)
        {
            TAnswer answer;

            try
            {
                answer = await send(cancellationToken);
            }
            catch (HttpRequestException) when (attempt < policy.MaxAttempts)
            {
                var transportWait = policy.DelayBeforeAttempt(attempt + 1);
                onRetry?.Invoke(attempt, HttpStatusCode.ServiceUnavailable, transportWait);
                await delay(transportWait, cancellationToken);
                continue;
            }

            var status = statusOf(answer);
            if (attempt >= policy.MaxAttempts || !IsTransient(status))
                return answer;

            var wait = policy.DelayBeforeAttempt(attempt + 1);
            onRetry?.Invoke(attempt, status, wait);
            discard?.Invoke(answer);

            await delay(wait, cancellationToken);
        }
    }
}

// How hard to try, as named profiles of attempts and delays.
public sealed class KustoRetryPolicy
{
    // Jittered so scheduled callers do not line their retries up and recreate the burst; locked because Random is not thread-safe.
    private static readonly Random _jitter = new();

    private KustoRetryPolicy(string name, int maxAttempts, TimeSpan baseDelay, TimeSpan maxDelay)
    {
        Name = name;
        MaxAttempts = maxAttempts;
        BaseDelay = baseDelay;
        MaxDelay = maxDelay;
    }

    public string Name { get; }

    public int MaxAttempts { get; }

    public TimeSpan BaseDelay { get; }

    public TimeSpan MaxDelay { get; }

    // Four attempts over about seven seconds: 1s, 2s, 4s.
    public static readonly KustoRetryPolicy Runtime =
        new("runtime", maxAttempts: 4, baseDelay: TimeSpan.FromSeconds(1), maxDelay: TimeSpan.FromSeconds(4));

    // Five attempts over about two minutes, because a throttled append succeeded about ten seconds later; a deploy can wait.
    public static readonly KustoRetryPolicy Deploy =
        new("deploy", maxAttempts: 5, baseDelay: TimeSpan.FromSeconds(10), maxDelay: TimeSpan.FromSeconds(60));

    // Exponential on the base, capped, then jittered by up to a quarter either way.
    public TimeSpan DelayBeforeAttempt(int attempt)
    {
        int step = Math.Max(0, attempt - 2);
        double scaled = BaseDelay.TotalMilliseconds * Math.Pow(2, step);
        double capped = Math.Min(scaled, MaxDelay.TotalMilliseconds);

        double jittered;
        lock (_jitter)
            jittered = capped * (0.75 + (_jitter.NextDouble() * 0.5));

        return TimeSpan.FromMilliseconds(jittered);
    }
}
