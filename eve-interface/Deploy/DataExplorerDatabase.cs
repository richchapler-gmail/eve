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

    public static async Task<(string QueryUri, string DatabaseName)?> LocateAsync(
        TokenCredential credential,
        DeployContext context,
        CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        string uri = $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}" +
                     $"/providers/Microsoft.Kusto/clusters/{DeployAzureDataExplorer.ClusterName(context)}?api-version={ClusterApiVersion}";

        using var response = await http.GetAsync(uri, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{DeployAzureDataExplorer.ClusterName(context)} could not be read: {(int)response.StatusCode} {response.ReasonPhrase}");

        var (state, queryUri) = DeployAzureDataExplorer.ReadCluster(await response.Content.ReadAsStringAsync(cancellationToken));

        // Said once from ARM's answer, rather than learned by every row's probe retrying a host name that is not there.
        if (!DeployAzureDataExplorer.HostAnswers(state))
            throw new InvalidOperationException($"{DeployAzureDataExplorer.ClusterName(context)} is {state}; its database cannot be read until it is running. The Azure Data Explorer row, or Prepare, starts it.");

        return string.IsNullOrWhiteSpace(queryUri) ? null : (queryUri, DeployAzureDataExplorer.DatabaseName(context));
    }
}
