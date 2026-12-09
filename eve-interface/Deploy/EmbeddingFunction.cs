using System;


namespace maas.Deploy;

// The embedding model's routes: DirectEndpoint for embed_text in the function app, which makes every vector, and fnEmbed's, the cluster's own,
// which nothing calls now. eve-documentation/DECISIONS.md#decision-every-embedding-is-made-in-the-function-app
public static class EmbeddingFunction
{
    public const string Name = "fnEmbed";

    // Also the deployment's name in appsettings.json's foundryModelDeployments. Changing it makes every stored vector incomparable with new ones.
    public const string Model = "text-embedding-3-large";

    private const string ApiVersion = "2024-06-01";

    // The cluster's own identity calls the model, because an update policy has no caller to pass on; it holds Cognitive Services OpenAI User.
    public static string Endpoint(string foundryAccountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(foundryAccountName);
        return $"https://{foundryAccountName}.cognitiveservices.azure.com/openai/deployments/{Model}/embeddings?api-version={ApiVersion};managed_identity=system";
    }

    // ai_embeddings signs in as the cluster only where this policy allows the usage.
    public const string ManagedIdentityPolicyCommand = """
        .alter-merge cluster policy managed_identity ```[{"ObjectId": "system", "AllowedUsages": "AzureAI"}]```
        """;

    // The same route without impersonation, which embed_text in the function app calls as its own identity, so its vectors compare with these.
    public static string DirectEndpoint(string foundryAccountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(foundryAccountName);
        return $"https://{foundryAccountName}.cognitiveservices.azure.com/openai/deployments/{Model}/embeddings?api-version={ApiVersion}";
    }

    // Data Explorer refuses every ai_embeddings call until a callout policy admits the endpoint; this one admits only our account.
    public static string CalloutPolicyCommand(string foundryAccountName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(foundryAccountName);
        return $$"""
            .alter-merge cluster policy callout ```[{"CalloutType": "azure_openai", "CalloutUriRegex": "^https://{{foundryAccountName}}\\.cognitiveservices\\.azure\\.com/openai/deployments/.*", "CanCall": true}]```
            """;
    }

    // Texts to embed in, a row out for each with its vector, and the reason in EmbeddingError when the model refused one. A table rather than one
    // text and one array, because ai_embeddings is a plugin no scalar function can call, and one call embeds many.
    public static string Command(string foundryAccountName)
    {
        string endpoint = Endpoint(foundryAccountName).Replace("'", "", StringComparison.Ordinal);

        return $$"""
            .create-or-alter function with (docstring = "Embeds each Text with {{Model}} on Azure OpenAI through the ai_embeddings plugin, as the cluster's own identity: a row out per text with its Embedding, and the reason for any failure in EmbeddingError.", folder = "graph", skipvalidation = true) {{Name}}(Texts:(Text:string)) {
                Texts
                | evaluate ai_embeddings(Text, '{{endpoint}}', dynamic({"RetriesOnThrottling": 2}), true)
                | project Text, Embedding = Text_embeddings, EmbeddingError = tostring(Text_embeddings_error)
            }
            """;
    }
}
