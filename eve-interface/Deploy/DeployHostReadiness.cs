using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Waits for a freshly created site's host name to resolve, polling a response rather than sleeping.
// Only a name-resolution failure is retried; any HTTP response means the host was reached, and other transport failures throw.
internal static class DeployHostReadiness
{
    // Long enough for an Azure-assigned host name; exceeding it returns false so the caller reports the host and this cap and fails the step.
    public static readonly TimeSpan DefaultCap = TimeSpan.FromMinutes(5);

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(5);

    // Returns true as soon as the host answers anything, false if the cap is reached with the name
    // still unresolved.
    public static async Task<bool> WaitForHostAsync(
        HttpClient http,
        string probeUri,
        string host,
        TimeSpan cap,
        TimeSpan interval,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        Func<long>? getTimestamp = null,
        Func<long, TimeSpan>? getElapsedTime = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        getTimestamp ??= Stopwatch.GetTimestamp;
        getElapsedTime ??= Stopwatch.GetElapsedTime;
        delayAsync ??= Task.Delay;
        long startedAt = getTimestamp();
        bool reported = false;

        while (true)
        {
            try
            {
                using var response = await http.GetAsync(probeUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                // Reached. What it said is the caller's problem, not this method's.
                if (reported)
                    log.Detail($"{host} resolved after {getElapsedTime(startedAt).TotalSeconds:0}s.");

                return true;
            }
            catch (HttpRequestException ex) when (IsNameResolutionFailure(ex))
            {
                if (getElapsedTime(startedAt) + interval > cap)
                    return false;

                // Said once rather than every poll, so a slow record produces one line instead of a
                // column of identical ones.
                if (!reported)
                {
                    log.Detail($"{host} does not resolve yet; waiting up to {cap.TotalMinutes:0} minutes for its DNS record to appear.");
                    reported = true;
                }

                await delayAsync(interval, cancellationToken);
            }
        }
    }

    // .NET 8 classifies this on the exception itself; the inner SocketException is the same signal
    // from the layer below, and is what a handler constructs when it reproduces the failure.
    public static bool IsNameResolutionFailure(HttpRequestException exception)
    {
        if (exception.HttpRequestError == HttpRequestError.NameResolutionError)
            return true;

        for (Exception? inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException socket &&
                socket.SocketErrorCode is SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData)
            {
                return true;
            }
        }

        return false;
    }
}
