using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.DeployFromGitHub;

// The yes-or-no questions waiting on the owner, asked of the function app as himself and printed on one line for eve-service's panel, which shows
// them, and his Yes or No to one of them, sent the same way.
public static class GetApprovals
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<int> RunAsync()
    {
        var (status, body) = await AskAsync(QueueTable.GetApprovalsFunctionName, "{}");
        Console.WriteLine(ApprovalList.Line(Questions(status, body)));
        return 0;
    }

    // answer is ApprovalList's one line of JSON: which question, the words he read, when they were read, and Yes or No.
    public static async Task<int> AnswerAsync(string answer)
    {
        var (status, body) = await AskAsync(QueueTable.AnswerApprovalFunctionName, answer);
        CheckSaved(status, body);
        return 0;
    }

    public static async Task<(int Status, string Body)> AskAsync(string functionName, string body)
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        string clientId = context.ApplicationClientId is { Length: > 0 } id ? id : throw new InvalidOperationException("eve's application registration could not be read");
        var token = await credential.GetTokenAsync(new TokenRequestContext([FunctionAppRoutes.UserScope(clientId)]), CancellationToken.None);

        using var request = FunctionAppRoutes.InvokeRequest(FunctionAppRoutes.FunctionUri(FunctionAppRoutes.HostFor(context.CallHandlerName), functionName), body, token.Token);
        using var response = await Http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    // The questions out of the function's envelope, each marked with whether Approve All may answer it; anything else is a failure said in its own words.
    public static JsonArray Questions(int status, string body)
    {
        var envelope = Envelope(body);
        if (status == 200 && envelope?["output"]?["questions"] is JsonArray questions)
        {
            var marked = (JsonArray)questions.DeepClone();
            foreach (var question in marked.OfType<JsonObject>())
                question[ApprovalList.InApproveAllField] = ApproveAllRules.IsInApproveAll(question["question"]?.ToString() ?? "", question["words"]?.ToString() ?? "");
            return marked;
        }
        throw new InvalidOperationException($"eve did not give the questions waiting on you: {envelope?["errors"]?[0]?["message"]?.ToString() ?? $"it answered {status}"}");
    }

    // Saved only when the function says so; its own words when it would not, and anything else is a failure too.
    public static void CheckSaved(int status, string body)
    {
        var envelope = Envelope(body);
        if (status == 200 && envelope?["output"]?["saved"] is JsonValue saved && saved.TryGetValue(out bool yes) && yes)
            return;
        throw new InvalidOperationException(envelope?["output"]?["message"]?.ToString() ?? $"Not saved: {envelope?["errors"]?[0]?["message"]?.ToString() ?? $"eve answered {status}"}");
    }

    public static JsonNode? Envelope(string body)
    {
        try { return JsonNode.Parse(body); }
        catch (JsonException) { return null; }
    }
}
