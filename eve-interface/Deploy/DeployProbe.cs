using System;
using System.Threading.Tasks;
using Azure;
using maas.Diagnostics;


namespace maas.Deploy;

// Holds "it is not there" apart from "I was not allowed to look": eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
internal readonly record struct DeployProbeRead<T>
{
    private DeployProbeRead(T? value, DeployStepPresence? unread)
    {
        Value = value;
        Unread = unread;
    }

    public T? Value { get; }

    // Set when the read did not produce the resource, carrying both the state and the evidence, so
    // the caller returns this rather than composing its own account of what happened.
    public DeployStepPresence? Unread { get; }

    public bool Found => Unread is null;

    public static DeployProbeRead<T> Read(T value) => new(value, null);

    public static DeployProbeRead<T> NotRead(DeployStepPresence presence) => new(default, presence);
}

// Shared plumbing for probes, which must never take the tab down: a failure becomes Unknown with a readable reason.
// See eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses.
internal static class DeployProbe
{
    // Probes run on every tab load, so their plumbing must not narrate itself into the deploy log.
    // Only the resulting status is user-facing.
    public static IDeployStepLog SilentLog { get; } = new NullLog();

    public static void Narrate(AppLog log, string summary, DeployStepPresence presence, bool priorDeployFailed)
    {
        bool failure = presence.State is DeployStepPresenceState.Missing or DeployStepPresenceState.Denied ||
            priorDeployFailed && presence.State is DeployStepPresenceState.Unknown or DeployStepPresenceState.Differs;
        if (failure)
            log.Error(summary);
        else
            log.Info(summary);
        foreach (string evidence in presence.Evidence)
            log.Info($"  {evidence}");
    }

    // How many times a probe is asked before its failure is believed, and how long between. One
    // network hiccup is not an answer about a resource.
    private const int Attempts = 3;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    // retryDelay is for tests, which would otherwise wait the real two seconds per retry.
    public static async Task<DeployStepPresence> GuardAsync(Func<Task<DeployStepPresence>> probe, TimeSpan? retryDelay = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await probe();
            }
            // An HttpClient that waited out its Timeout throws a cancellation with a TimeoutException inside: a slow answer, retried below, not a caller stopping.
            catch (OperationCanceledException ex) when (!IsTransient(ex))
            {
                throw;
            }
            catch (Exception ex)
            {
                // A transient transport failure is not a verdict on the resource, so only the transport is retried.
                // Refusals, 404s and bad requests are real answers, and asking again only makes them slower.
                if (attempt < Attempts && IsTransient(ex))
                {
                    await Task.Delay(retryDelay ?? RetryDelay);
                    continue;
                }

                string reason = Summarize(ex);

                // A refusal keeps its own name rather than being flattened into Unknown, classified once here for every probe.
                return DeployStepPresence.ReadsAsDenial(reason)
                    ? DeployStepPresence.Denied(reason)
                    : DeployStepPresence.Unknown(reason);
            }
        }
    }

    // A failure of the connection rather than the request, matched on type through the whole chain because the cause can sit several levels down.
    internal static bool IsTransient(Exception exception) => FailureChain.IsConnectionFailure(exception);

    // The whole chain, because the wrapper rarely names the cause; one rule keeps every page
    // describing a failure the same way.
    private static string Summarize(Exception exception) => FailureChain.Describe(exception);

    // Ask for the resource rather than whether it exists, because a bool cannot separate a 404 from a refusal: eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
    public static async Task<DeployProbeRead<T>> ReadAsync<T>(
        Func<Task<Response<T>>> read,
        string request,
        string subject,
        string absentRemedy)
    {
        try
        {
            var response = await read();
            return DeployProbeRead<T>.Read(response.Value);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return DeployProbeRead<T>.NotRead(DeployStepPresence
                .Missing(subject)
                .Showing(
                    $"{request} -> 404",
                    "Azure answered clearly: it is not there",
                    absentRemedy));
        }

        // Status first, wording second. A 403 is a refusal whatever the body says, and the wording
        // catches the services that refuse with a 200-shaped error or an unhelpful status.
        catch (RequestFailedException ex) when (ex.Status is 401 or 403
            || DeployStepPresence.ReadsAsDenial($"{ex.Status} {ex.ErrorCode} {ex.Message}"))
        {
            string reason = $"{ex.Status} {ex.ErrorCode}: {ex.Message.Split('\n')[0].Trim()}";

            return DeployProbeRead<T>.NotRead(DeployStepPresence
                .Denied($"{subject} could not be read - {reason}")
                .Showing(
                    $"{request} -> refused",
                    reason,
                    "this is a permission, not a missing resource; nothing here says it is gone",
                    "grant this identity read access, then check again"));
        }
    }

    private sealed class NullLog : IDeployStepLog
    {
        public void Step(string message)
        {
        }

        public void Detail(string message)
        {
        }

        public void Success(string message)
        {
        }

        public void Error(string message)
        {
        }
    }
}
