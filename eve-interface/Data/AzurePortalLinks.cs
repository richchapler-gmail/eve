using System;

namespace maas.Data;

// Addresses in the Azure portal a page links to, so what an MCP tool did in Azure can be seen where it was done.
public static class AzurePortalLinks
{
    // The storage account's list of containers, where the lexicons and benchmarks containers hold what the download tools fetched, opened
    // in eve's tenant, since a browser signed in elsewhere is refused with the wrong issuer; null until a deploy has named all four.
    public static Uri? StorageContainers(string? tenantId, string? subscriptionId, string? resourceGroup, string? account)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(subscriptionId) || string.IsNullOrWhiteSpace(resourceGroup) || string.IsNullOrWhiteSpace(account))
            return null;
        return new Uri("https://portal.azure.com/#@" + Uri.EscapeDataString(tenantId.Trim()) + "/resource/subscriptions/" + Uri.EscapeDataString(subscriptionId.Trim())
            + "/resourceGroups/" + Uri.EscapeDataString(resourceGroup.Trim())
            + "/providers/Microsoft.Storage/storageAccounts/" + Uri.EscapeDataString(account.Trim()) + "/containersList");
    }
}
