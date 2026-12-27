using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// Finding Eve's Kusto database on the Azure Data Explorer cluster, for the steps that grant roles on it, or connect to it.
// The query URI is read back from ARM on every run; null means the cluster is not there yet.
public static class DataExplorerDatabase
{
    private const string ClusterApiVersion = "2023-08-15";

    public static Task<(string QueryUri, string DatabaseName)?> LocateAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
        => ReadAsync(credential, context, toBeQueried: true, cancellationToken);

    // The database's address alone, for a row that writes it down and asks the database nothing, so the nightly stop does not concern it.
    public static Task<(string QueryUri, string DatabaseName)?> AddressAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
        => ReadAsync(credential, context, toBeQueried: false, cancellationToken);

    private static async Task<(string QueryUri, string DatabaseName)?> ReadAsync(
        TokenCredential credential,
        DeployContext context,
        bool toBeQueried,
        CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        string uri = $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}" +
                     $"/providers/Microsoft.Kusto/clusters/{DeployAzureDataExplorer.ClusterName(context)}?api-version={ClusterApiVersion}";

        using var response = await http.GetAsync(uri, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{DeployAzureDataExplorer.ClusterName(context)} could not be read: {(int)response.StatusCode} {response.ReasonPhrase}");

        return QueryUri(DeployAzureDataExplorer.ClusterName(context), await response.Content.ReadAsStringAsync(cancellationToken), toBeQueried) is { } queryUri
            ? (queryUri, DeployAzureDataExplorer.DatabaseName(context))
            : null;
    }

    // The query URI in ARM's answer. A stop is said once from that answer, rather than learned by every row's probe retrying a host name that is not there.
    public static string? QueryUri(string clusterName, string body, bool toBeQueried)
    {
        var (state, queryUri) = DeployAzureDataExplorer.ReadCluster(body);
        bool absent = string.IsNullOrWhiteSpace(queryUri);
        if ((toBeQueried || absent) && !DeployAzureDataExplorer.HostAnswers(state))
            throw new InvalidOperationException(maas.Diagnostics.DataExplorerStoppedFailure.NotRunning(clusterName, state));

        return absent ? null : queryUri;
    }
}
