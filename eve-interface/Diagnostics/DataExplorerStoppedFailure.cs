using System;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;

namespace maas.Diagnostics;

// The one place that decides a Data Explorer failure means the cluster is stopped rather than broken or offline.
// eve-documentation/DECISIONS.md#platform-a-stopped-data-explorer-cluster-does-not-resolve
public static class DataExplorerStoppedFailure
{
    public const string Sentence = "Data Explorer is stopped; eve is starting it, which takes a few minutes.";

    public const string KustoHostSuffix = ".kusto.windows.net";

    // Windows and Linux word an unresolved host differently, and the function app runs on Linux.
    private static readonly string[] NoSuchHost = ["No such host is known", "Name or service not known"];

    // A host name that does not resolve, against a Kusto host: a stopped cluster's DNS record is withdrawn while it is stopped.
    public static bool Matches(Exception? exception)
        => IsNameResolutionFailure(exception) && NamesKustoHost(exception);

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

    private static bool NamesNoSuchHost(string? message)
        => NoSuchHost.Any(words => (message ?? string.Empty).Contains(words, StringComparison.OrdinalIgnoreCase));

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
