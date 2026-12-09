using System;
using System.Net.Http;
using System.Net.Sockets;

namespace maas.Diagnostics;

// The one place that decides a Data Explorer failure means the cluster is stopped rather than broken or offline.
// eve-documentation/DECISIONS.md#platform-a-stopped-data-explorer-cluster-does-not-resolve
public static class DataExplorerStoppedFailure
{
    public const string Sentence = "Azure Data Explorer is stopped; MaaS is starting it, which takes a few minutes.";

    public const string KustoHostSuffix = ".kusto.windows.net";

    private const string NoSuchHost = "No such host is known";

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

            if (current.Message.Contains(NoSuchHost, StringComparison.OrdinalIgnoreCase))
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
