using System.Net;
using System.Net.Sockets;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// Before a run, each name that is unique across Azure is asked of public DNS: one that answers and is not this instance's own belongs to someone else,
// and a deploy into it would fail minutes in. A soft-deleted name answers nothing here, and its step says so when Azure refuses it.
public static class CheckNames
{
    public sealed record Name(string Resource, string Value, string Host);

    // Every globally unique name the instance makes, with the address Azure publishes for it once it exists; a test instance makes no parent,
    // since its cluster, gateway and namespace are prod's and answer in DNS by design, and a further copy no storage account, which is the first copy's.
    public static IReadOnlyList<Name> For(DeployContext context)
    {
        var names = new List<Name>
        {
            new("Key Vault", context.KeyVaultName, $"{context.KeyVaultName}.vault.azure.net"),
            new("Function App", context.CallHandlerName, $"{context.CallHandlerName}.azurewebsites.net"),
            new("Foundry", context.FoundryAccountName, $"{context.FoundryAccountName}.cognitiveservices.azure.com")
        };
        if (!context.SharesStorage)
            names.Insert(1, new("Storage Account", context.CallHandlerStorageName, $"{context.CallHandlerStorageName}.blob.core.windows.net"));
        if (!context.SharesParents)
        {
            names.Add(new("Data Explorer", DeployAzureDataExplorer.ClusterName(context), $"{DeployAzureDataExplorer.ClusterName(context)}.{context.Location}.kusto.windows.net"));
            names.Add(new("API Management", DeployAzureApiManagement.ServiceName(context), $"{DeployAzureApiManagement.ServiceName(context)}.azure-api.net"));
            names.Add(new("Event Hub", DeployAzureEventHub.NamespaceName(context), $"{DeployAzureEventHub.NamespaceName(context)}.servicebus.windows.net"));
        }
        return names;
    }

    // Taken means the name answers in DNS while the instance's group holds no resource of that kind, so it is a stranger's.
    public static async Task<int> RunAsync(DeployContext context, Func<string, Task<bool>> ownedByInstance)
    {
        int taken = 0;
        foreach (var name in For(context))
        {
            if (string.IsNullOrWhiteSpace(name.Value))
            {
                Console.WriteLine($"::error title=Names::{name.Resource} has no name declared");
                taken++;
                continue;
            }

            bool answers = await AnswersAsync(name.Host);
            bool owned = answers && await ownedByInstance(name.Resource);
            string verdict = !answers ? "free" : owned ? "this instance's own" : "taken by another subscription";
            Console.WriteLine(answers && !owned ? $"::error title=Names::{name.Resource} {name.Value} is {verdict}" : $"{name.Resource} {name.Value}: {verdict}");
            if (answers && !owned)
                taken++;
        }

        Console.WriteLine(taken == 0 ? "Names: every name is free or this instance's own" : $"Names: {taken} taken");
        return taken == 0 ? 0 : 1;
    }

    public static async Task<bool> AnswersAsync(string host)
    {
        try
        {
            return (await Dns.GetHostAddressesAsync(host)).Length > 0;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
