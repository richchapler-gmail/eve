using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager.Network;
using Azure.ResourceManager.Network.Models;
using Azure.ResourceManager.PrivateDns;
using Azure.ResourceManager.Resources;
using Azure.ResourceManager.Storage;


namespace maas.Deploy;

// The call handler needs a blob private endpoint because policy disables public storage access and RBAC cannot bypass that.
// The app has run without reaching queues or tables since their endpoints were removed, so only blob has an endpoint and a DNS zone.
internal static class DeployCallHandlerNetwork
{
    // Flex Consumption requires Microsoft.App subnet delegation because it runs on Container Apps infrastructure.
    private const string FlexDelegationService = "Microsoft.App/environments";

    public const string AppSubnetName = "app";
    private const string EndpointSubnetName = "endpoints";

    // Private to this deployment and never peered, so the range only has to avoid colliding with
    // itself. A /16 split into two /24s leaves room to add subnets without renumbering.
    private const string VnetAddressSpace = "10.100.0.0/16";
    private const string AppSubnetPrefix = "10.100.1.0/24";
    private const string EndpointSubnetPrefix = "10.100.2.0/24";

    // The one storage sub-resource this app actually reaches: the deployment package lives in blob.
    public const string StorageSubResource = "blob";

    // Private DNS zones and their links are global resources. Passing the deployment's region is
    // rejected, and the SDK offers no named constant for it.
    private static readonly AzureLocation GlobalLocation = new("global");

    // Returns the subnet the Function App integrates into, which is the one piece of this the
    // caller needs in order to wire up the site.
    public static async Task<ResourceIdentifier> EnsureAsync(
        ResourceGroupResource resourceGroup,
        StorageAccountResource storage,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var vnet = await EnsureVirtualNetworkAsync(resourceGroup, context, log, cancellationToken);

        ResourceIdentifier appSubnet = SubnetId(vnet, AppSubnetName);
        ResourceIdentifier endpointSubnet = SubnetId(vnet, EndpointSubnetName);

        await EnsurePrivateEndpointAsync(
            resourceGroup,
            storage,
            vnet,
            endpointSubnet,
            context,
            log,
            cancellationToken);

        return appSubnet;
    }

    private static async Task<VirtualNetworkResource> EnsureVirtualNetworkAsync(
        ResourceGroupResource resourceGroup,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string vnetName = context.CallHandlerVnetName;
        var networks = resourceGroup.GetVirtualNetworks();

        if (await networks.ExistsAsync(vnetName, cancellationToken: cancellationToken))
        {
            log.Step($"Reusing virtual network {vnetName}");

            var existing = await networks.GetAsync(vnetName, cancellationToken: cancellationToken);
            return await ReconcileNetworkAsync(existing.Value, context, log, cancellationToken);
        }

        log.Step($"Creating virtual network {vnetName}");
        var data = new VirtualNetworkData
        {
            Location = new AzureLocation(context.Location),
            AddressPrefixes = { VnetAddressSpace }
        };

        data.Subnets.Add(new SubnetData
        {
            Name = AppSubnetName,
            AddressPrefix = AppSubnetPrefix,
            Delegations =
            {
                new ServiceDelegation
                {
                    Name = "flex",
                    ServiceName = FlexDelegationService
                }
            }
        });

        // Private endpoints require network policies off on their subnet.
        data.Subnets.Add(new SubnetData
        {
            Name = EndpointSubnetName,
            AddressPrefix = EndpointSubnetPrefix,
            PrivateEndpointNetworkPolicy = VirtualNetworkPrivateEndpointNetworkPolicy.Disabled
        });

        var operation = await networks.CreateOrUpdateAsync(WaitUntil.Completed, vnetName, data, cancellationToken);
        log.Success($"Virtual network ready: {vnetName}");
        return operation.Value;
    }

    // Reconcile the endpoint subnet policy because private endpoints cannot land while it is enabled.
    // Record but do not rewrite delegation differences, which Azure refuses once the subnet holds resources.
    private static async Task<VirtualNetworkResource> ReconcileNetworkAsync(
        VirtualNetworkResource vnet,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var appSubnet = vnet.Data.Subnets.FirstOrDefault(subnet => string.Equals(subnet.Name, AppSubnetName, StringComparison.OrdinalIgnoreCase));
        var endpointSubnet = vnet.Data.Subnets.FirstOrDefault(subnet => string.Equals(subnet.Name, EndpointSubnetName, StringComparison.OrdinalIgnoreCase));

        var observed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["subnets.app.delegation"] = appSubnet?.Delegations.FirstOrDefault()?.ServiceName,
            ["subnets.endpoints.privateEndpointNetworkPolicy"] = endpointSubnet?.PrivateEndpointNetworkPolicy?.ToString()
        };

        var convergeable = PermanentResourceCheck.Report("azure-call-handler-network", observed, context, log);

        if (convergeable.Count == 0)
            return vnet;

        foreach (var divergence in convergeable)
        {
            switch (divergence.Setting.Path)
            {
                case "subnets.endpoints.privateEndpointNetworkPolicy" when endpointSubnet is not null:
                    endpointSubnet.PrivateEndpointNetworkPolicy = VirtualNetworkPrivateEndpointNetworkPolicy.Disabled;

                    // The subnet rather than the whole network: a network-scoped write would resend
                    // every subnet, including ones this helper did not create.
                    await vnet.GetSubnets().CreateOrUpdateAsync(
                        WaitUntil.Completed, EndpointSubnetName, endpointSubnet, cancellationToken);
                    break;

                // A subnet the network does not have cannot be converged, and creating one here
                // would be this helper inventing address space nobody allocated.
                default:
                    log.Error($"Not converged: {divergence}. The subnet it names is not on {vnet.Data.Name}.");
                    continue;
            }

            log.Detail($"Converging {divergence}");
        }

        var refreshed = await vnet.GetAsync(cancellationToken: cancellationToken);
        return refreshed.Value;
    }

    private static async Task EnsurePrivateEndpointAsync(
        ResourceGroupResource resourceGroup,
        StorageAccountResource storage,
        VirtualNetworkResource vnet,
        ResourceIdentifier endpointSubnet,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string zoneName = $"privatelink.{StorageSubResource}.core.windows.net";
        string endpointName = context.CallHandlerPrivateEndpointName;

        var zone = await EnsureDnsZoneAsync(resourceGroup, zoneName, vnet, log, cancellationToken);

        var endpoints = resourceGroup.GetPrivateEndpoints();

        if (await endpoints.ExistsAsync(endpointName, cancellationToken: cancellationToken))
        {
            log.Step($"Reusing private endpoint {endpointName}");

            var existing = await endpoints.GetAsync(endpointName, cancellationToken: cancellationToken);

            // The group id is still checked because the wrong storage sub-resource looks like a network fault, even though Azure will not converge it here.
            PermanentResourceCheck.Report(
                "azure-call-handler-private-endpoint",
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["properties.privateLinkServiceConnections.groupIds"] =
                        existing.Value.Data.PrivateLinkServiceConnections.FirstOrDefault()?.GroupIds.FirstOrDefault()
                },
                context,
                log);

            return;
        }

        log.Step($"Creating private endpoint {endpointName}");

        var data = new PrivateEndpointData
        {
            Location = new AzureLocation(context.Location),
            Subnet = new SubnetData { Id = endpointSubnet },
            PrivateLinkServiceConnections =
            {
                new NetworkPrivateLinkServiceConnection
                {
                    Name = StorageSubResource,
                    PrivateLinkServiceId = storage.Id,
                    GroupIds = { StorageSubResource }
                }
            }
        };

        var operation = await endpoints.CreateOrUpdateAsync(WaitUntil.Completed, endpointName, data, cancellationToken);

        // The DNS zone group makes the storage host name resolve to the private endpoint instead of the blocked public address.
        var groups = operation.Value.GetPrivateDnsZoneGroups();

        var groupData = new PrivateDnsZoneGroupData
        {
            PrivateDnsZoneConfigs =
            {
                new PrivateDnsZoneConfig
                {
                    Name = StorageSubResource,
                    PrivateDnsZoneId = zone.Id
                }
            }
        };

        await groups.CreateOrUpdateAsync(WaitUntil.Completed, "default", groupData, cancellationToken);

        log.Success($"Private endpoint ready: {endpointName}");
    }

    private static async Task<PrivateDnsZoneResource> EnsureDnsZoneAsync(
        ResourceGroupResource resourceGroup,
        string zoneName,
        VirtualNetworkResource vnet,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var zones = resourceGroup.GetPrivateDnsZones();

        PrivateDnsZoneResource zone;

        if (await zones.ExistsAsync(zoneName, cancellationToken: cancellationToken))
        {
            var existing = await zones.GetAsync(zoneName, cancellationToken: cancellationToken);
            zone = existing.Value;
        }
        else
        {
            log.Step($"Creating private DNS zone {zoneName}");

            var operation = await zones.CreateOrUpdateAsync(
                WaitUntil.Completed,
                zoneName,
                new PrivateDnsZoneData(GlobalLocation),
                cancellationToken: cancellationToken);

            zone = operation.Value;
        }

        // A zone with no link to the network is a zone nothing queries.
        var links = zone.GetVirtualNetworkLinks();
        string linkName = vnet.Data.Name;

        if (await links.ExistsAsync(linkName, cancellationToken: cancellationToken))
            return zone;

        var linkData = new VirtualNetworkLinkData(GlobalLocation)
        {
            VirtualNetworkId = vnet.Id,

            // The endpoints register themselves through their zone group. Auto-registration would
            // additionally publish every VM in the network, which is not wanted here.
            RegistrationEnabled = false
        };

        await links.CreateOrUpdateAsync(WaitUntil.Completed, linkName, linkData, cancellationToken: cancellationToken);
        return zone;
    }

    private static ResourceIdentifier SubnetId(VirtualNetworkResource vnet, string subnetName)
    {
        var subnet = vnet.Data.Subnets.FirstOrDefault(
            candidate => string.Equals(candidate.Name, subnetName, StringComparison.OrdinalIgnoreCase));

        if (subnet is null || subnet.Id is null)
            throw new InvalidOperationException(
                $"Virtual network {vnet.Data.Name} has no {subnetName} subnet, so the call handler cannot reach its storage privately. " +
                $"Delete the network and re-run this step, or add a {subnetName} subnet to it by hand.");

        return subnet.Id;
    }
}