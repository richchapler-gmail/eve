using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// Eve Jobs, the gateway's MCP server for scheduled jobs: Data Factory calls a job that uses a model as an MCP tool, as a chat calls hers, and nobody else is
// let in. decision-the-factory-schedules-and-anything-with-a-model-goes-through-mcp
public static class JobServer
{
    public static string Name(DeployContext context) => $"{context.PermanentPrefix}-jobs-mcp";
    public static string ApiName(DeployContext context) => $"{context.PermanentPrefix}-jobs";

    public static string Endpoint(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{Name(context)}/mcp";

    // The jobs offered, by the function each is; a tool's name on the gateway leads with the instance's prefix.
    public static IReadOnlyList<string> Tools { get; } = [ChunkRefining.FunctionName];

    // The tool's resource on the gateway; a caller names the function alone. platform-an-api-management-mcp-tool-is-named-by-its-display-name
    public static string ToolName(DeployContext context, string function) => $"{context.PermanentPrefix}_{function}";

    private const string TokenVariable = "factoryToken";

    // Only this instance's own factory: a token Entra signed for the function app's audience whose object id is the factory's identity. A person's token, a
    // developer's and another instance's factory's all name another id.
    private static string FactoryCheck(DeployContext context, string clientId, string factoryPrincipalId, string tokenSource)
        => $"<validate-jwt {tokenSource} failed-validation-httpcode=\"401\" failed-validation-error-message=\"Unauthorized\" require-expiration-time=\"true\" output-token-variable-name=\"{TokenVariable}\">"
            + $"<openid-config url=\"https://login.microsoftonline.com/{context.TenantId}/v2.0/.well-known/openid-configuration\" />"
            + $"<audiences>{string.Concat(FunctionAppAuthentication.Audiences(clientId).Select(audience => $"<audience>{audience}</audience>"))}</audiences>"
            // A managed identity's token is of the version the registration accepts, and each version names its issuer its own way.
            + $"<issuers><issuer>https://login.microsoftonline.com/{context.TenantId}/v2.0</issuer><issuer>https://sts.windows.net/{context.TenantId}/</issuer></issuers>"
            + $"<required-claims><claim name=\"oid\" match=\"all\"><value>{factoryPrincipalId}</value></claim></required-claims>"
            + "</validate-jwt>";

    public static string ServerPolicy(DeployContext context, string clientId, string factoryPrincipalId)
        => "<policies><inbound><base />"
            + FactoryCheck(context, clientId, factoryPrincipalId, "header-name=\"Authorization\"")
            + $"<set-header name=\"{DeployApiManagementMcpServer.ForwardedTokenHeader}\" exists-action=\"override\"><value>{SecurityElement.Escape(DeployApiManagementMcpServer.ForwardedHeaderExpression)}</value></set-header>"
            + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // Checks the token again, since this address answers without the MCP server, then calls the function app as the gateway, naming no person: a job is eve's
    // own, and whatever person, channel or admin the caller claims is taken away.
    public static string ApiPolicy(DeployContext context, string clientId, string factoryPrincipalId)
        => "<policies><inbound><base />"
            + FactoryCheck(context, clientId, factoryPrincipalId, $"token-value='@({DeployApiManagementMcpServer.ForwardedPart(0)}.Replace(\"Bearer \", \"\"))'")
            + DeployApiManagementMcpServer.ArgumentsBodyPolicy
            + string.Concat(new[] { TranscribeClient.UserHeader, TranscribeClient.UserNameHeader, TranscribeClient.AdminHeader, OwnerPress.SignedInFromHeader, TranscribeClient.ChannelHeader, DeployApiManagementMcpServer.ForwardedTokenHeader }
                .Select(header => $"<set-header name=\"{header}\" exists-action=\"delete\" />"))
            + $"<{DeployApiManagementMcpServer.IdentityPolicy} resource=\"{ApplicationApiExposure.IdentifierUri(clientId)}\" />"
            + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // Where a live policy, as the gateway answers it, first departs from the one a deploy would write, or null when they are the same. Read whole and as XML, since
    // a second caller let in by hand, or the check itself turned into plain words, still holds every word a search would look for.
    public static string? PolicyDifference(string? answer, string written)
    {
        try
        {
            string? live = JsonNode.Parse(answer ?? "")?["properties"]?["value"]?.GetValue<string>();
            return live is null ? "no policy" : Difference(XElement.Parse(live), XElement.Parse(written));
        }
        catch (Exception exception) when (exception is JsonException or XmlException or InvalidOperationException)
        {
            return "a policy that cannot be read";
        }
    }

    // The gateway lays a policy out its own way, so only spacing, comments and the order of attributes may differ. Names where, never what, since it goes to Logs.
    private static string? Difference(XElement live, XElement written)
    {
        static string Words(string text) => Regex.Replace(text, @"\s+", " ").Trim();
        static string Own(XElement element) => string.Join('\n', element.Attributes().OrderBy(attribute => attribute.Name.ToString(), StringComparer.Ordinal).Select(attribute => $"{attribute.Name}={Words(attribute.Value)}")
            .Append(Words(string.Concat(element.Nodes().OfType<XText>().Select(text => text.Value)))));

        if (live.Name != written.Name || Own(live) != Own(written))
            return written.Name.LocalName;
        List<XElement> has = [.. live.Elements()], wants = [.. written.Elements()];
        string? within = has.Zip(wants, Difference).FirstOrDefault(difference => difference is not null);
        return within is not null ? $"{written.Name.LocalName}/{within}" : has.Count == wants.Count ? null : written.Name.LocalName;
    }
}
