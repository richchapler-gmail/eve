using System;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;

namespace maas.Diagnostics;

// A call given up because Azure said the cluster is on its nightly stop or on its way back; until its host name is withdrawn it only fails to answer.
public sealed class DataExplorerStoppedException(string clusterName, string state)
    : TimeoutException(DataExplorerStoppedFailure.NotRunning(clusterName, state));

// The one place that decides a Data Explorer failure means the cluster is stopped rather than broken or offline.
// platform-a-stopped-data-explorer-cluster-does-not-resolve
public static class DataExplorerStoppedFailure
{
    public const string Sentence = "Data Explorer is stopped; eve is starting it, which takes a few minutes.";

    public const string KustoHostSuffix = ".kusto.windows.net";

    // Windows and Linux word an unresolved host differently, and the function app runs on Linux.
    private static readonly string[] NoSuchHost = ["No such host is known", "Name or service not known"];

    // Azure's own word, or a host name that does not resolve, against a Kusto host: a stopped cluster's DNS record is withdrawn while it is stopped.
    public static bool Matches(Exception? exception)
        => SaidByAzure(exception) || (IsNameResolutionFailure(exception) && NamesKustoHost(exception));

    public static bool IsNameResolutionFailure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError })
                return true;

            if (current is SocketException { SocketErrorCode: SocketError.HostNotFound })
                return true;

            if (NamesNoSuchHost(current.Message))
                return true;
        }

        return false;
    }

    // The same test on a message alone, as Logs keeps it, for reading back a failure whose exception is gone.
    public static bool MessageMatches(string? message)
        => NamesNoSuchHost(message) && (message ?? string.Empty).Contains(KustoHostSuffix, StringComparison.OrdinalIgnoreCase);

    // Either way a stop is worded, for a failure kept as words alone.
    public static bool Names(string? message) => MessageMatches(message) || NamesStop(message);

    // What a deploy row says of a cluster that is not running, kept beside the test below that reads it back from Logs.
    public static string NotRunning(string clusterName, string state)
        => $"{clusterName} is {state}; {UntilRunning}. The Azure Data Explorer row, or Prepare, starts it.";

    private const string UntilRunning = "its database cannot be read until it is running";

    private static readonly string[] StopStates = ["Stopped", "Stopping", "Starting"];

    // The states a cluster passes through on its nightly stop and back, in none of which it can be read.
    public static bool IsStopState(string? clusterState) => StopStates.Contains(clusterState, StringComparer.OrdinalIgnoreCase);

    // A deploy row that met the stop, in eve's words or in Azure's when it refuses a schema script. A deleted cluster is worded the same but for its state, and is no stop.
    public static bool NamesStop(string? message)
        => StopStates.Any(state => (message ?? string.Empty).Contains($" is {state}; {UntilRunning}", StringComparison.Ordinal)
            || (message ?? string.Empty).Contains($"Cannot fetch databases while resource is in state '{state}'", StringComparison.Ordinal));

    private static bool NamesNoSuchHost(string? message)
        => NoSuchHost.Any(words => (message ?? string.Empty).Contains(words, StringComparison.OrdinalIgnoreCase));

    private static bool SaidByAzure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DataExplorerStoppedException)
                return true;
        }

        return false;
    }

    private static bool NamesKustoHost(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains(KustoHostSuffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
