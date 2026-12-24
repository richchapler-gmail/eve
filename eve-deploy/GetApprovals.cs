using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.DeployFromGitHub;

// The yes-or-no questions waiting on the owner, asked of the function app as himself and printed on one line for eve-service's panel, which shows them.
public static class GetApprovals
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<int> RunAsync()
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        string clientId = context.ApplicationClientId is { Length: > 0 } id ? id : throw new InvalidOperationException("eve's application registration could not be read");
        var token = await credential.GetTokenAsync(new TokenRequestContext([FunctionAppRoutes.UserScope(clientId)]), CancellationToken.None);

        using var request = FunctionAppRoutes.InvokeRequest(FunctionAppRoutes.FunctionUri(FunctionAppRoutes.HostFor(context.CallHandlerName), QueueTable.GetApprovalsFunctionName), "{}", token.Token);
        using var response = await Http.SendAsync(request);
        Console.WriteLine(ApprovalList.Line(Questions((int)response.StatusCode, await response.Content.ReadAsStringAsync())));
        return 0;
    }

    // The questions out of the function's envelope; anything else is a failure said in its own words.
    public static JsonArray Questions(int status, string body)
    {
        JsonNode? envelope = null;
        try { envelope = JsonNode.Parse(body); } catch (JsonException) { }
        if (status == 200 && envelope?["output"]?["questions"] is JsonArray questions)
            return (JsonArray)questions.DeepClone();
        throw new InvalidOperationException($"eve did not give the questions waiting on you: {envelope?["errors"]?[0]?["message"]?.ToString() ?? $"it answered {status}"}");
    }
}
