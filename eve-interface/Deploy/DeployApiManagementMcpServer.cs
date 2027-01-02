using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// Eve MCP in the gateway: Eve Functions, the function app's routes as a REST API called as the gateway's own identity, and an MCP server offering its operations as tools.
// The token comes from the gateway's identity rather than a subscription key, because the function app admits only a token carrying Functions.Invoke.
// Eve MCP admits only a member of Eve Users, signed in through the gateway's own sign-in (EveOAuth) and so by Entra, and names that person to the function, so a turn joins its owner's memory.
public sealed class DeployApiManagementMcpServer : IDeployStep
{
    public const string StepId = "api-management-mcp-server";
    // Named from the deployment's prefix, so a deployment under another prefix serves its own address, {prefix}-mcp/mcp.
    public static string RestApiName(DeployContext context) => $"{context.PermanentPrefix}-functions";
    public static string McpServerName(DeployContext context) => $"{context.PermanentPrefix}-mcp";
    public const string SendToolName = maas.Providers.TranscribeClient.SendFunctionName;

    // The tools Eve MCP offers, each one operation of Eve Functions under the same name.
    public const string EnrichPromptToolName = maas.Providers.EnrichClient.FunctionName;
    public const string ReadLogsToolName = maas.Data.LogQuery.ReadLogsFunctionName;
    // What a run says of itself as it works, an admin's alone as reading Logs is.
    public const string SendLogToolName = maas.Data.LogQuery.SendLogFunctionName;
    public const string GetCitationToolName = maas.Data.Citations.FunctionName;
    public const string DownloadLexiconToolName = maas.Data.LexiconDefinitions.DownloadFunctionName;
    public const string StageLexiconToolName = maas.Data.LexiconDefinitions.StageFunctionName;
    public const string ImportLexiconToolName = maas.Data.LexiconDefinitions.ImportFunctionName;

    // Only an admin's call goes further than the function app's own check; the gateway says who is one in the admin header.
    public static IReadOnlyList<string> LexiconToolNames { get; } = [DownloadLexiconToolName, StageLexiconToolName, ImportLexiconToolName];

    // eve's evaluation tools; create and run are an admin's or eve's alone, which the function app checks from the same admin header.
    public static IReadOnlyList<string> EvaluationToolNames { get; } = [maas.Data.EvaluationToolNames.List, maas.Data.EvaluationToolNames.Create, maas.Data.EvaluationToolNames.Run, maas.Data.EvaluationToolNames.Read, maas.Data.RunDetail.FunctionName, maas.Data.AnswerThumbs.SetFunctionName, maas.Data.AnswerThumbs.ListFunctionName];

    // eve's benchmark tools, an admin's alone as the lexicon tools are, in the order a set is loaded: download, import, stage.
    public static IReadOnlyList<string> BenchmarkToolNames { get; } = [maas.Data.BenchmarkFiles.DownloadFunctionName, maas.Data.BenchmarkFiles.ImportFunctionName, maas.Data.BenchmarkFiles.StageFunctionName];

    // What eve has cost, for a chat and the web interface alike, an admin's alone.
    public const string GetCostToolName = maas.Data.CostAnswer.FunctionName;

    // The prices every call is charged at, read and changed, an admin's alone as cost is.
    public static IReadOnlyList<string> PriceToolNames { get; } = [maas.Data.PriceAnswer.GetFunctionName, maas.Data.PriceAnswer.SetFunctionName];

    // The model each of eve's own jobs runs on, read and chosen, and the prompts they send, read, changed and tried, an admin's alone as every setting is.
    public static IReadOnlyList<string> ModelToolNames { get; } = [maas.Data.JobModels.GetFunctionName, maas.Data.JobModels.SetFunctionName, maas.Data.PromptTable.GetFunctionName, maas.Data.PromptTable.SetFunctionName, maas.Data.PromptTrial.FunctionName];

    // How much eve stores, table by table, an admin's alone as cost is.
    public const string GetDataSizeToolName = maas.Data.DataSize.FunctionName;
    public const string GetFunctionsToolName = maas.Data.FunctionList.FunctionName;
    public const string FindCodeToolName = maas.Data.CodeTable.FunctionName;

    // Whether a query keeps the rules for a fast one, an admin's alone.
    public const string ValidateQueryToolName = maas.Data.QueryRules.FunctionName;

    // The queue of eve's work and the owner's, read and changed, the queue manager's turn entered, and Logs' errors put on it, an admin's alone.
    public static IReadOnlyList<string> QueueToolNames { get; } = [maas.Data.QueueTable.GetFunctionName, maas.Data.QueueTable.SetFunctionName, maas.Data.QueueAsks.FunctionName, maas.Data.ErrorTriage.FunctionName];

    // Who has used eve, and one Entra account added to Eve Users, an admin's alone.
    public static IReadOnlyList<string> UserToolNames { get; } = [maas.Data.ListUsers.FunctionName, maas.Data.AddUser.FunctionName];

    // eve's journal, read and written, an admin's alone.
    public static IReadOnlyList<string> JournalToolNames { get; } = [maas.Data.JournalTable.ReadFunctionName, maas.Data.JournalTable.WriteFunctionName];

    // Every decision, the owner's and the build's, read and recorded, an admin's alone as the queue is.
    public static IReadOnlyList<string> DecisionToolNames { get; } = [maas.Data.DecisionsTable.GetFunctionName, maas.Data.DecisionsTable.SetFunctionName];

    // Metadata, read by an admin as the web interface's Metadata page does: the excluded words, read and changed, the lexicons' words and the locations.
    public static IReadOnlyList<string> MetadataToolNames { get; } = [maas.Data.ExcludedWordsTable.GetFunctionName, maas.Data.ExcludedWordsTable.SetFunctionName, maas.Data.LexiconWords.GetFunctionName, maas.Data.GeoNamesLocations.ListLocationsFunctionName, maas.Data.NameWords.ListFunctionName];

    // Configure, read and changed by an admin, as the web interface's Configure page does: the instructions and Enrich's packing settings.
    public static IReadOnlyList<string> ConfigureToolNames { get; } = [maas.Data.ConfigureAnswer.GetInstructionsFunctionName, maas.Data.ConfigureAnswer.SetInstructionFunctionName,
        maas.Data.ConfigureAnswer.GetEnrichSettingsFunctionName, maas.Data.ConfigureAnswer.SetEnrichSettingsFunctionName];

    // The benchmarks, read by an admin as the web interface's Benchmarks page does: each set, its questions, and how they are dealt into sets.
    public static IReadOnlyList<string> BenchmarkReadToolNames { get; } = [maas.Data.BenchmarkAnswer.ListFunctionName, maas.Data.BenchmarkAnswer.GetQuestionsFunctionName,
        maas.Data.BenchmarkAnswer.GetQuestionSetsFunctionName, maas.Data.BenchmarkAnswer.SetContestFunctionName, maas.Data.BenchmarkAnswer.AddQuestionSetVersionFunctionName];

    // What memory holds, read by an admin as the web interface's Operational page does: turns, chunks, the cache and the graph, drawn as the
    // desktop drew them, the scheduled runs, Silver and Gold made on asking, the graph's words judged, a chunk filed again as what it was, a memory turned down by the person it is of,
    // the chunking models compared, a few memories married into Gold, Silver and Gold nodes made from a named handful and traced back.
    public static IReadOnlyList<string> OperationalToolNames { get; } = [maas.Data.OperationalAnswer.GetTranscriptsFunctionName, maas.Data.OperationalAnswer.GetChunksFunctionName,
        maas.Data.OperationalAnswer.GetCacheFunctionName, maas.Data.OperationalAnswer.GetGraphFunctionName, maas.Data.TranscriptTurnView.FunctionName, maas.Data.TurnAverages.FunctionName,
        maas.Data.GraphDrawing.GetDrawingFunctionName, maas.Data.GraphDrawing.GetSelectionFunctionName,
        maas.Data.LogsPage.FunctionName, maas.Data.NightlyRuns.FunctionName, maas.Data.ChunkDistilling.FunctionName,
        maas.Data.ChunkRechunking.FunctionName, maas.Data.ChunkingComparison.FunctionName, maas.Data.NodeJudging.FunctionName,
        maas.Data.KeptJokes.MarkFunctionName, maas.Data.MemoryThumbs.SetFunctionName, maas.Data.MemoryThumbs.ListFunctionName,
        maas.Data.SilverMaking.ToolName, maas.Data.GoldMaking.ToolName, maas.Data.NodeRecall.FunctionName, maas.Data.NodeMaking.SilverFunctionName, maas.Data.NodeMaking.GoldFunctionName, maas.Data.NodeMaking.BackfillFunctionName, maas.Data.NodeMaking.LineageFunctionName];

    // The name each person's assistant goes by, read and chosen by that person alone, so no admin list guards it.
    public static IReadOnlyList<string> AssistantNameToolNames { get; } = [maas.Data.AssistantNames.GetFunctionName, maas.Data.AssistantNames.SetFunctionName];

    // Each person's own dictionary, read and changed by that person alone, so no admin list guards it.
    public static IReadOnlyList<string> DictionaryToolNames { get; } = [maas.Data.DictionaryWordsTable.GetFunctionName, maas.Data.DictionaryWordsTable.SetFunctionName];

    // Eve Remote, Hearth asked how it is, stopped and started, the memory files it keeps and the jobs it does by name, an admin's alone as the queue is.
    public static IReadOnlyList<string> HearthToolNames { get; } = [maas.Data.HearthWork.GetStatusFunctionName, maas.Data.HearthWork.StopFunctionName, maas.Data.HearthWork.StartFunctionName,
        maas.Data.HearthWork.ListMemoryFilesFunctionName, maas.Data.HearthWork.ReadMemoryFileFunctionName, maas.Data.HearthWork.WriteMemoryFileFunctionName, maas.Data.HearthWork.RunJobFunctionName,
        maas.Data.HearthPhotos.ListFunctionName, maas.Data.HearthPhotos.GetFunctionName];

    // What a chat asked for that only a press on the web page starts, listed for an admin and answered from the page alone.
    public static IReadOnlyList<string> OwnerPressToolNames { get; } = [maas.Data.OwnerPress.ListFunctionName, maas.Data.OwnerPress.AnswerFunctionName];

    // The photos, added, found, shown and put on the graph by an admin alone, as the web interface's Photos page does.
    public static IReadOnlyList<string> PhotoToolNames { get; } = [maas.Data.PhotosTable.AddFunctionName, maas.Data.PhotosTable.FindFunctionName, maas.Data.PhotosTable.GetFunctionName, maas.Data.GraphPortraits.SetFunctionName];

    // What was already said or decided about a question eve is about to ask, an admin's alone as the queue and Decisions are.
    public const string FindAnswerToolName = maas.Data.EarlierAnswers.FunctionName;
    public const string GetQuestionsAskedToolName = maas.Data.EarlierAnswers.AskedFunctionName;

    // Emptying recorded data, an admin's alone, as the web interface's Purge page does.
    public const string PurgeToolName = maas.Purge.PurgeRecordedData.ToolName;

    public static IReadOnlyList<string> ToolNames { get; } = [EnrichPromptToolName, SendToolName, ReadLogsToolName, SendLogToolName, GetCitationToolName, .. LexiconToolNames, .. EvaluationToolNames, .. BenchmarkToolNames, GetCostToolName, .. PriceToolNames, .. QueueToolNames, .. UserToolNames, .. JournalToolNames, .. DecisionToolNames, .. MetadataToolNames, .. ConfigureToolNames, .. ModelToolNames, .. BenchmarkReadToolNames, .. OperationalToolNames, .. AssistantNameToolNames, .. DictionaryToolNames, PurgeToolName, .. HearthToolNames, .. OwnerPressToolNames, .. PhotoToolNames, GetDataSizeToolName, GetFunctionsToolName, FindCodeToolName, FindAnswerToolName, ValidateQueryToolName, GetQuestionsAskedToolName];

    public const string IdentityPolicy = "authentication-managed-identity";

    // The gateway names the channel every tool call came through, so the function records it rather than trusting the model's word.
    // Matched without its quotes, because the policy is read back inside JSON, where every quote arrives escaped.
    public const string ChannelPolicy = "Eve-Channel";
    public const string SignInPolicy = "validate-jwt";

    // The token the MCP server's policy checked rides to Eve Functions' policy in this header, the one header APIM is reported to carry from an MCP server to its REST API; Eve Functions checks it again and removes it.
    public const string ForwardedTokenHeader = "Ocp-Apim-Subscription-Key";

    // A tool call with one argument rides in the same header, after this marker, since the gateway sends that argument's bare value as the body.
    // platform-a-lone-tool-argument-reaches-the-api-as-its-bare-value
    public const string ArgumentsMarker = " eve-arguments:";

    public static readonly string ForwardedHeaderExpression = $$"""
        @{
            string forwarded = context.Request.Headers.GetValueOrDefault("Authorization", "");
            try
            {
                JObject call = context.Request.Body.As<JObject>(preserveContent: true);
                JObject arguments = call["params"]["arguments"] as JObject;
                if (arguments != null && arguments.Count == 1)
                {
                    forwarded = forwarded + "{{ArgumentsMarker}}" + Convert.ToBase64String(Encoding.UTF8.GetBytes(arguments.ToString(Newtonsoft.Json.Formatting.None)));
                }
            }
            catch (Exception) { }
            return forwarded;
        }
        """;

    // The forwarded header split at the marker: the token before it, the one argument's object after it.
    public static string ForwardedPart(int part)
        => $"context.Request.Headers.GetValueOrDefault(\"{ForwardedTokenHeader}\", \"\").Split(new[] {{ \"{ArgumentsMarker}\" }}, StringSplitOptions.None)[{part}]";

    public static readonly string ArgumentsBodyPolicy =
        $"<choose><when condition=\"@(context.Request.Headers.GetValueOrDefault(&quot;{ForwardedTokenHeader}&quot;, &quot;&quot;).Contains(&quot;{ArgumentsMarker}&quot;))\"><set-body>"
        + System.Security.SecurityElement.Escape($"@(Encoding.UTF8.GetString(Convert.FromBase64String({ForwardedPart(1)})))")
        + "</set-body></when></choose>";
    public const string TokenVariable = "eveToken";

    // Where Claude learns which sign-in Eve MCP asks for (RFC 9728), answered by the gateway itself.
    public static string ProtectedResourceApiName(DeployContext context) => $"{context.PermanentPrefix}-oauth-protected-resource";
    public const string ProtectedResourcePath = ".well-known/oauth-protected-resource";
    public static string ProtectedResourceOperationName(DeployContext context) => $"{context.PermanentPrefix}-mcp-protected-resource";
    private const string TemplateResource = "eve.Deploy.azure-api-management-mcp-server.json";
    private const string FileTemplateResource = "eve.Deploy.azure-api-management-operation-web-interface-file.json";

    // What the gateway last took from the whole template, kept on the gateway so a run from anywhere can read it.
    // decision-the-gateway-is-republished-only-when-what-it-serves-changed
    public static string PublishedName(DeployContext context) => $"{context.PermanentPrefix}-mcp-published";

    // The note while a write is under way; it equals no template's hash, so a write that fails or is cut off is never taken for the last good one.
    public const string WritingNote = "writing";

    // One write of the gateway between its two notes; whatever ends it early leaves the first, so the next deploy writes the whole gateway.
    public static async Task WriteBetweenNotesAsync(Func<string, Task> writeNote, string published, Func<Task> write)
    {
        await writeNote(WritingNote);
        await write();
        await writeNote(published);
    }

    // The template, every policy it is given and the Azure values it was given, the web interface's page not among them; equal means the tools
    // would not change. decision-the-gateway-is-republished-only-when-what-it-serves-changed
    public string Published(DeployContext context, string functionAppHost, string clientId, string usersGroupId)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            PublishesTools(context) + "\n" + functionAppHost + "\n" + clientId + "\n" + usersGroupId)))[..32].ToLowerInvariant();

    // Each module's digest as last published, so a republish writes only the modules that changed.
    public static string PublishedModulesName(DeployContext context) => $"{context.PermanentPrefix}-mcp-published-modules";

    // The digests are kept beside the publish they were written with, since a build without them republishes the whole gateway and leaves them stale.
    public static string PublishedModulesValue(string published, IEnumerable<string> digests)
        => string.Join(" ", new[] { "for:" + published }.Concat(digests));

    // The digests kept, or null, so every module is written, when none are or they were not written beside the gateway's last publish.
    public static IReadOnlySet<string>? PublishedModules(string? value, string? lastPublished)
    {
        var words = (value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || string.IsNullOrEmpty(lastPublished) || words[0] != "for:" + lastPublished)
            return null;
        return words.Skip(1).ToHashSet(StringComparer.Ordinal);
    }

    // Left out of TemplateParameters, so whether the server exists never moves the hash that says whether the tools changed.
    public const string McpServerExistsParameter = "mcpServerExists";

    // MCP servers and their tools exist only from this management API version on.
    public const string McpApiVersion = "2025-09-01-preview";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string?> _signedInObjectId;
    private readonly Func<string?> _build;
    private readonly Func<IReadOnlyList<WhatsNewRelease>> _whatsNew;

    public DeployApiManagementMcpServer(Func<string, TokenCredential> credentialFactory, Func<string?>? signedInObjectId = null, Func<string?>? build = null, Func<IReadOnlyList<WhatsNewRelease>>? whatsNew = null)
    {
        _credentialFactory = credentialFactory;
        _signedInObjectId = signedInObjectId ?? (() => null);
        _build = build ?? (() => null);
        _whatsNew = whatsNew ?? (() => []);
    }

    // The admins list starts as whoever deploys it first; a named value cannot be empty, so no one is "none".
    public static string FirstAdmins(string? signedInObjectId)
        => string.IsNullOrWhiteSpace(signedInObjectId) ? EveOAuth.NobodyBlocked : signedInObjectId.Trim();

    public string Id => StepId;

    public string? DeployResultKey => "mcpServerEndpoint";

    public string? ExpectedName(DeployContext context) => McpServerName(context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    // What Claude's custom connector is pointed at: the gateway, the server's path, and the streamable HTTP endpoint.
    public static string Endpoint(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{McpServerName(context)}/mcp";

    internal static string ApisUri(DeployContext context, string path, string apiVersion)
        => $"{DeployArm.BaseUri}{DeployAzureApiManagement.ServiceResourceId(context)}/apis/{path}?api-version={apiVersion}";

    public static string ProtectedResourceUrl(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{ProtectedResourcePath}/{McpServerName(context)}/mcp";

    // What the gateway asks Entra for on Claude's behalf, under Eve MCP's address, since the registration exposes that address.
    public static string SignInScope(DeployContext context) => $"{Endpoint(context)}/{maas.Providers.FunctionAppRoutes.UserScopeName}";

    // What the step publishes, its template and every policy it hands the template, so a change to the web interface's page or the sign-in redeploys
    // it, as a change to this file alone did before; the host and ids are placeholders, being Azure's, not the source's.
    public string? Publishes(DeployContext context)
        => PublishesTools(context) + string.Concat(WebInterface.ServedFiles(context).Select(file => $"\nwebInterface {file.Name}=" + file.Policy));

    private static string PublishesTools(DeployContext context)
        => ArmTemplateDeployment.ReadEmbedded(TemplateResource) + "\n"
            + string.Join("\n", TemplateParameters(context, "host", Guid.Empty.ToString(), Guid.Empty.ToString()).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));

    public static Dictionary<string, string> TemplateParameters(DeployContext context, string functionAppHost, string clientId, string usersGroupId) => new()
    {
        ["serviceName"] = DeployAzureApiManagement.ServiceName(context),
        ["namePrefix"] = context.PermanentPrefix,
        ["functionAppHost"] = functionAppHost,
        ["restApiPolicy"] = RestApiPolicy(context, clientId, usersGroupId),
        ["mcpServerPolicy"] = McpServerPolicy(context, usersGroupId),
        ["protectedResourcePolicy"] = ProtectedResourcePolicy(context),
        ["oauthMetadataPolicy"] = EveOAuth.MetadataPolicy(context),
        ["oauthRegisterPolicy"] = EveOAuth.RegisterPolicy(context),
        ["oauthAuthorizePolicy"] = EveOAuth.AuthorizePolicy(context, clientId),
        ["oauthCallbackPolicy"] = EveOAuth.CallbackPolicy(context, clientId, usersGroupId),
        ["oauthTokenPolicy"] = EveOAuth.TokenPolicy(context, usersGroupId),
        ["devicePolicy"] = HearthDevice.Policy(context, clientId),
        ["sharesGateway"] = context.SharesParents ? "true" : "false",
        ["toolNamePrefix"] = ToolNamePrefix(context)
    };

    // A tool's resource is unique across one gateway, so an instance sharing another's leads it with its prefix; whoever calls the tool names the function alone.
    // platform-api-management-refuses-two-mcp-tools-of-one-name
    public static string ToolNamePrefix(DeployContext context) => context.SharesParents ? context.PermanentPrefix + "_" : "";

    // Checks the token the MCP server forwarded, names its person to the function app and calls as the gateway; a call with no valid token, or a blocked
    // person's, is refused here too, since this address answers without the MCP server. decision-a-blocked-person-is-refused-at-both-doors
    public static string RestApiPolicy(DeployContext context, string clientId, string usersGroupId)
        => "<policies><inbound><base />"
            + EveOAuth.TokenCheck(context, usersGroupId, $"token-value='@({ForwardedPart(0)}.Replace(\"Bearer \", \"\"))'", TokenVariable)
            + EveOAuth.BlockedCheck(context, TokenVariable)
            + ArgumentsBodyPolicy
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserHeader}\" exists-action=\"override\"><value>@(((Jwt)context.Variables[\"{TokenVariable}\"]).Claims.GetValueOrDefault(\"oid\", \"\"))</value></set-header>"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserNameHeader}\" exists-action=\"override\"><value>@(System.Uri.EscapeDataString(((Jwt)context.Variables[\"{TokenVariable}\"]).Claims.GetValueOrDefault(\"name\", \"\")))</value></set-header>"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.AdminHeader}\" exists-action=\"override\"><value>{EveOAuth.AdminExpression(context, TokenVariable)}</value></set-header>"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.AgentHeader}\" exists-action=\"override\"><value>{EveOAuth.AgentExpression(context, TokenVariable)}</value></set-header>"
            + $"<set-header name=\"{maas.Data.OwnerPress.SignedInFromHeader}\" exists-action=\"override\"><value>{EveOAuth.SignedInFromExpression(TokenVariable)}</value></set-header>"
            + $"<set-header name=\"{ForwardedTokenHeader}\" exists-action=\"delete\" />"
            + $"<{IdentityPolicy} resource=\"{ApplicationApiExposure.IdentifierUri(clientId)}\" />"
            + $"<set-header name=\"{ChannelPolicy}\" exists-action=\"override\"><value>claude</value></set-header>"
            + "</inbound><backend><base /></backend><outbound><base />" + PlainOutputPolicy + "</outbound><on-error><base /></on-error></policies>";

    // A chat is shown a tool's output as plain text rather than the invoke envelope around it, since it draws the envelope as one escaped string;
    // a failure is said as its errors. Only this API's callers, the MCP tools, are answered so: the desktop calls the function app directly.
    public static readonly string PlainOutputPolicy =
        "<choose><when condition=\"@(context.Response.StatusCode == 200)\"><set-body>"
        + System.Security.SecurityElement.Escape(PlainOutputExpression)
        + "</set-body><set-header name=\"Content-Type\" exists-action=\"override\"><value>text/plain; charset=utf-8</value></set-header></when></choose>";

    public const string PlainOutputExpression = """
        @{
            string text = context.Response.Body.As<string>(preserveContent: true);
            if (text == null || !text.TrimStart().StartsWith("{")) { return text; }
            JObject envelope = JObject.Parse(text);
            JToken output = envelope["output"];
            if (output != null && output.Type == JTokenType.String) { return output.Value<string>(); }
            JArray errors = envelope["errors"] as JArray;
            if (errors != null && errors.Count > 0)
            {
                string said = "Failed:";
                foreach (JToken error in errors) { said += " " + (string)error["message"]; }
                return said;
            }
            return output == null || output.Type == JTokenType.Null ? text : output.ToString();
        }
        """;

    // Admits a token the gateway's own sign-in issued, refuses a blocked person, forwards the token to Eve Functions, and on a refusal points Claude at where to sign in.
    public static string McpServerPolicy(DeployContext context, string usersGroupId)
        => "<policies><inbound><base />"
            + EveOAuth.TokenCheck(context, usersGroupId, "header-name=\"Authorization\"", TokenVariable)
            + EveOAuth.BlockedCheck(context, TokenVariable)
            + $"<set-header name=\"{ForwardedTokenHeader}\" exists-action=\"override\"><value>{System.Security.SecurityElement.Escape(ForwardedHeaderExpression)}</value></set-header>"
            + "</inbound><backend><base /></backend><outbound><base /></outbound>"
            + "<on-error><base /><choose><when condition='@(context.Response.StatusCode == 401)'><return-response><set-status code=\"401\" reason=\"Unauthorized\" />"
            + $"<set-header name=\"WWW-Authenticate\" exists-action=\"override\"><value>Bearer error=\"invalid_token\", resource_metadata=\"{ProtectedResourceUrl(context)}\"</value></set-header>"
            + "</return-response></when></choose></on-error></policies>";

    // The protected resource metadata Claude reads after a 401: Eve MCP, the gateway's own sign-in as its authorization server, and its one scope.
    public static string ProtectedResourcePolicy(DeployContext context)
    {
        string metadata = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["resource"] = Endpoint(context),
            ["authorization_servers"] = new[] { EveOAuth.Issuer(context) },
            ["bearer_methods_supported"] = new[] { "header" },
            ["scopes_supported"] = new[] { EveOAuth.Scope(context) }
        });

        return "<policies><inbound><return-response><set-status code=\"200\" reason=\"OK\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/json</value></set-header>"
            + $"<set-body>{System.Security.SecurityElement.Escape(metadata)}</set-body>"
            + "</return-response></inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";
    }

    // The REST API's policy must ask for the gateway's own token and name the signed-in person, or the function app answers 401 or records the turn under no one.
    public static bool PolicyCallsAsTheGateway(string? policyBody)
        => policyBody is not null && policyBody.Contains(IdentityPolicy, StringComparison.Ordinal)
            && policyBody.Contains("set-header", StringComparison.Ordinal) && policyBody.Contains(ChannelPolicy, StringComparison.Ordinal)
            && policyBody.Contains(maas.Providers.TranscribeClient.UserHeader, StringComparison.Ordinal) && policyBody.Contains(SignInPolicy, StringComparison.Ordinal);

    // The REST API's policy must say who is an admin on every call, over anything the caller sent, or a lexicon tool trusts the caller's word.
    public static bool PolicyNamesAdmins(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains(maas.Providers.TranscribeClient.AdminHeader, StringComparison.Ordinal)
            && policyBody.Contains(EveOAuth.AdminsName(context), StringComparison.Ordinal);

    // The REST API's policy must say which of eve's own is calling, or a developer's account is treated as a person's.
    public static bool PolicyNamesAgents(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains(maas.Providers.TranscribeClient.AgentHeader, StringComparison.Ordinal)
            && policyBody.Contains(EveOAuth.AgentsName(context), StringComparison.Ordinal);

    // Each door reads the blocked list itself, or a blocked person's token opens the one that does not until it runs out.
    public static bool PolicyRefusesTheBlocked(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains(EveOAuth.BlockedName(context), StringComparison.Ordinal);

    // The REST API's policy must say where each call was signed in, over anything the caller sent, or a chat says it is the page.
    public static bool PolicyNamesWhereSignedIn(string? policyBody)
        => policyBody is not null && policyBody.Contains(maas.Data.OwnerPress.SignedInFromHeader, StringComparison.Ordinal)
            && policyBody.Contains(maas.Data.OwnerPress.SignedInFromClaim, StringComparison.Ordinal);

    // The REST API's outbound must unwrap the invoke envelope, or a chat is shown escaped JSON.
    public static bool PolicyShowsPlainOutput(string? policyBody)
        => policyBody is not null && policyBody.Contains("text/plain", StringComparison.Ordinal) && policyBody.Contains("JTokenType.String", StringComparison.Ordinal);

    // The MCP server's policy must check the sign-in, or anyone with the address writes into someone's memory.
    public static bool PolicyRequiresSignIn(string? policyBody)
        => policyBody is not null && policyBody.Contains(SignInPolicy, StringComparison.Ordinal) && policyBody.Contains(ForwardedTokenHeader, StringComparison.Ordinal)
            && !policyBody.Contains(IdentityPolicy, StringComparison.Ordinal);

    // A sign-in check that names no group admits every person in the tenant, guests included.
    public static bool PolicyRequiresGroup(string? policyBody, string? usersGroupId)
        => policyBody is not null && !string.IsNullOrWhiteSpace(usersGroupId)
            && policyBody.Contains("required-claims", StringComparison.Ordinal) && policyBody.Contains(usersGroupId, StringComparison.OrdinalIgnoreCase);

    private static string NamedValueUri(DeployContext context, string name)
        => $"{DeployArm.BaseUri}{DeployAzureApiManagement.ServiceResourceId(context)}/namedValues/{name}?api-version={DeployAzureApiManagement.ApiVersion}";

    // Made once and never rewritten: a new signing key signs everyone out, and the blocked list is the owner's to edit in the
    // portal.
    private static async Task EnsureNamedValueAsync(HttpClient http, DeployContext context, string name, Func<string> value, bool secret, IDeployStepLog log, CancellationToken cancellationToken)
    {
        using (var existing = await http.GetAsync(NamedValueUri(context, name), cancellationToken))
        {
            if (existing.StatusCode == HttpStatusCode.OK)
            {
                log.Detail($"{name} is already held; kept as it is.");
                return;
            }
        }

        log.Step($"Creating the named value {name}");
        string body = System.Text.Json.JsonSerializer.Serialize(new { properties = new { displayName = name, value = value(), secret } });
        using var created = await http.PutAsync(NamedValueUri(context, name), new StringContent(body, System.Text.Encoding.UTF8, "application/json"), cancellationToken);
        if (!created.IsSuccessStatusCode)
            throw new InvalidOperationException($"Creating {name} failed with {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync(cancellationToken)}");

        // Named values are made asynchronously; a policy naming one before it exists is refused.
        for (int attempt = 0; attempt < 30; attempt++)
        {
            using var check = await http.GetAsync(NamedValueUri(context, name), cancellationToken);
            if (check.StatusCode == HttpStatusCode.OK)
                return;
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        throw new InvalidOperationException($"{name} was created but never appeared.");
    }

    // A named value's text, or null when the gateway holds none.
    internal static async Task<string?> ReadNamedValueAsync(HttpClient http, DeployContext context, string name, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(NamedValueUri(context, name), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            return null;
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("properties", out var properties) && properties.TryGetProperty("value", out var value) ? value.GetString() : null;
    }

    internal static async Task WriteNamedValueAsync(HttpClient http, DeployContext context, string name, string value, CancellationToken cancellationToken)
    {
        string body = System.Text.Json.JsonSerializer.Serialize(new { properties = new { displayName = name, value, secret = false } });
        using var written = await http.PutAsync(NamedValueUri(context, name), new StringContent(body, System.Text.Encoding.UTF8, "application/json"), cancellationToken);
        if (!written.IsSuccessStatusCode)
            throw new InvalidOperationException($"Writing {name} failed with {(int)written.StatusCode}: {await written.Content.ReadAsStringAsync(cancellationToken)}");
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();

            async Task<(HttpStatusCode Status, string Body)> GetAsync(string uri)
            {
                using var response = await http.GetAsync(uri, cancellationToken);
                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                evidence.Add($"GET {uri} -> {(int)response.StatusCode}");
                return (response.StatusCode, body);
            }

            var server = await GetAsync(ApisUri(context, McpServerName(context), McpApiVersion));
            if (server.Status == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(McpServerName(context)).Showing([.. evidence]);
            if (server.Status != HttpStatusCode.OK)
                return DeployStepPresence.Unknown($"{McpServerName(context)} could not be read: {(int)server.Status}").Showing([.. evidence]);

            foreach (string toolName in ToolNames)
            {
                var tool = await GetAsync(ApisUri(context, $"{McpServerName(context)}/tools/{ToolNamePrefix(context)}{toolName}", McpApiVersion));
                if (tool.Status != HttpStatusCode.OK)
                    return DeployStepPresence.Differs($"{McpServerName(context)} has no {toolName} tool").Showing([.. evidence]);
            }

            var policy = await GetAsync(ApisUri(context, $"{RestApiName(context)}/policies/policy", DeployAzureApiManagement.ApiVersion) + "&format=rawxml");
            if (policy.Status != HttpStatusCode.OK || !PolicyCallsAsTheGateway(policy.Body))
                return DeployStepPresence.Differs($"{RestApiName(context)} does not call the function app as the gateway's identity naming its channel").Showing([.. evidence]);

            evidence.Add($"{RestApiName(context)} calls the function app with {IdentityPolicy} and names its channel and person");
            if (!PolicyNamesAdmins(policy.Body, context))
                return DeployStepPresence.Differs($"{RestApiName(context)} does not say who is an admin, so the lexicon tools would refuse everyone through the gateway").Showing([.. evidence]);
            if (!PolicyNamesAgents(policy.Body, context))
                return DeployStepPresence.Differs($"{RestApiName(context)} does not say which developer, tester or manager is calling, so one signed in as itself would be taken for a person").Showing([.. evidence]);
            if (!PolicyRefusesTheBlocked(policy.Body, context))
                return DeployStepPresence.Differs($"{RestApiName(context)} does not read the blocked list, so a blocked person's sign-in works there until it runs out").Showing([.. evidence]);
            if (!PolicyNamesWhereSignedIn(policy.Body))
                return DeployStepPresence.Differs($"{RestApiName(context)} does not say where a call was signed in, so no press on the web page would start anything").Showing([.. evidence]);
            if (!PolicyShowsPlainOutput(policy.Body))
                return DeployStepPresence.Differs($"{RestApiName(context)} answers a chat with the invoke envelope, not its output as plain text").Showing([.. evidence]);

            var serverPolicy = await GetAsync(ApisUri(context, $"{McpServerName(context)}/policies/policy", McpApiVersion) + "&format=rawxml");
            if (serverPolicy.Status != HttpStatusCode.OK || !PolicyRequiresSignIn(serverPolicy.Body))
                return DeployStepPresence.Differs($"{McpServerName(context)} admits callers without a sign-in").Showing([.. evidence]);
            if (!PolicyRefusesTheBlocked(serverPolicy.Body, context))
                return DeployStepPresence.Differs($"{McpServerName(context)} does not read the blocked list, so a blocked person's sign-in works there until it runs out").Showing([.. evidence]);

            string? usersGroupId = (context.EveUsersGroupId ?? await DeployEveUsers.ResolveGroupIdAsync(credential, context, cancellationToken));
            if (!PolicyRequiresGroup(serverPolicy.Body, usersGroupId))
                return DeployStepPresence.Differs($"{McpServerName(context)} admits any signed-in person, not only members of {DeployEveUsers.Name(context)}").Showing([.. evidence]);

            var metadata = await GetAsync(ApisUri(context, $"{ProtectedResourceApiName(context)}/operations/{ProtectedResourceOperationName(context)}", DeployAzureApiManagement.ApiVersion));
            if (metadata.Status != HttpStatusCode.OK)
                return DeployStepPresence.Differs($"{ProtectedResourceUrl(context)} is not answered, so Claude cannot learn where to sign in").Showing([.. evidence]);

            foreach (string operation in EveOAuth.OperationNames(context))
            {
                var served = await GetAsync(ApisUri(context, $"{EveOAuth.ApiName(context)}/operations/{operation}", DeployAzureApiManagement.ApiVersion));
                if (served.Status != HttpStatusCode.OK)
                    return DeployStepPresence.Differs($"{EveOAuth.Issuer(context)} does not answer {operation}, so Claude cannot sign in").Showing([.. evidence]);
            }

            foreach (string namedValue in new[] { EveOAuth.SigningKeyName(context), EveOAuth.BlockedName(context), EveOAuth.AdminsName(context), EveOAuth.AgentsName(context) })
            {
                var held = await GetAsync(NamedValueUri(context, namedValue));
                if (held.Status != HttpStatusCode.OK)
                    return DeployStepPresence.Differs($"the gateway holds no {namedValue}, so its sign-in cannot sign or check a token").Showing([.. evidence]);
            }

            var devicePolicy = await GetAsync(ApisUri(context, $"{HearthDevice.ApiName(context)}/policies/policy", DeployAzureApiManagement.ApiVersion) + "&format=rawxml");
            if (devicePolicy.Status != HttpStatusCode.OK || !HearthDevice.PolicyRequiresDeviceKey(devicePolicy.Body, context))
                return DeployStepPresence.Differs($"{HearthDevice.RouteUrl(context)} does not check a device's token against {maas.Data.HearthWork.DeviceName}'s key").Showing([.. evidence]);
            var deviceKey = await GetAsync(NamedValueUri(context, HearthDevice.KeyNamedValueName(context)));
            if (deviceKey.Status != HttpStatusCode.OK)
                return DeployStepPresence.Differs($"the gateway holds no {HearthDevice.KeyNamedValueName(context)}, so the device door has no key to check").Showing([.. evidence]);

            evidence.Add($"{McpServerName(context)} requires the gateway's own sign-in, {EveOAuth.Issuer(context)}, carrying {DeployEveUsers.Name(context)}, and {ProtectedResourceUrl(context)} says where");
            return DeployStepPresence.Exists(Endpoint(context)).Showing([.. evidence]);
        });

    // A tool renamed leaves its old tool and operation behind, and the template then fails validation, since the old operation still names a
    // request type the schema no longer holds; each is deleted first, and one already gone is no error. A name offered again
    // comes off this list, or the next deploy that leaves its module alone takes the new tool away.
    public static IReadOnlyList<string> RetiredToolNames { get; } = [];

    private static async Task RetireToolsAsync(HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        foreach (string name in RetiredToolNames)
        {
            foreach (string uri in new[] { ApisUri(context, $"{McpServerName(context)}/tools/{ToolNamePrefix(context)}{name}", "2025-09-01-preview"), ApisUri(context, $"{RestApiName(context)}/operations/{name}", "2024-05-01") })
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
                request.Headers.TryAddWithoutValidation("If-Match", "*");
                using var response = await http.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NoContent)
                    log.Detail($"retired {name}: {uri.Split('?')[0].Split("/apis/")[1]}");
                else if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
                    throw new InvalidOperationException($"Retiring {name} failed with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(cancellationToken)}");
            }
        }
    }

    // The request types a page of the gateway's operations names, each with the schema that holds it, and the next page's address.
    public static (IReadOnlyList<(string Schema, string Type)> Types, string? NextPage) RequestTypes(string operationsPage)
    {
        var page = JsonNode.Parse(operationsPage);
        var types = new List<(string Schema, string Type)>();
        foreach (var operation in page?["value"] as JsonArray ?? [])
            foreach (var representation in operation?["properties"]?["request"]?["representations"] as JsonArray ?? [])
                if (representation?["schemaId"]?.GetValue<string>() is { Length: > 0 } schema && representation["typeName"]?.GetValue<string>() is { Length: > 0 } type)
                    types.Add((schema, type));
        return (types, page?["nextLink"]?.GetValue<string>() is { Length: > 0 } next ? next : null);
    }

    // The template with each type an operation on the gateway names and the template lacks added empty to its schema, since the gateway refuses the
    // whole schema otherwise; another branch's tool on the test copy is one. platform-a-gateway-schema-cannot-drop-a-type-an-operation-names
    public static (string Template, IReadOnlyList<string> Kept) KeepTypesInUse(string template, IEnumerable<(string Schema, string Type)> inUse)
    {
        var root = JsonNode.Parse(template)!;
        var bySchema = inUse.Distinct().ToLookup(used => used.Schema, used => used.Type, StringComparer.Ordinal);
        var kept = new List<string>();
        foreach (var module in root["resources"]!.AsArray())
        {
            var nested = module?["properties"]?["template"];
            foreach (var resource in nested?["resources"] as JsonArray ?? [])
            {
                if (resource?["type"]?.GetValue<string>() != "Microsoft.ApiManagement/service/apis/schemas")
                    continue;
                // Each schema's file names it by a variable, the last part of the resource's name.
                string variable = resource["name"]!.GetValue<string>().Split("variables('")[^1].Split('\'')[0];
                string schema = nested!["variables"]?[variable]?.GetValue<string>()
                    ?? throw new InvalidOperationException($"The schema {resource["name"]} is not named by a variable, so the types in use on it cannot be kept.");
                var held = resource["properties"]!["document"]!["components"]!["schemas"]!.AsObject();
                foreach (string type in bySchema[schema].Where(type => !held.ContainsKey(type)).Order(StringComparer.Ordinal))
                {
                    held[type] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                    kept.Add($"{schema} {type}");
                }
            }
        }
        return (root.ToJsonString(), kept);
    }

    private static async Task<IReadOnlyList<(string Schema, string Type)>> ReadTypesInUseAsync(HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var inUse = new List<(string Schema, string Type)>();
        string? uri = ApisUri(context, $"{RestApiName(context)}/operations", "2024-05-01");
        while (uri is not null)
        {
            using var response = await http.GetAsync(uri, cancellationToken);
            // No API yet, so nothing on it is in use.
            if (response.StatusCode == HttpStatusCode.NotFound)
                break;
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"Reading the operations of {RestApiName(context)} failed with {(int)response.StatusCode}: {DeployArm.Trim(body)}");
            var (types, next) = RequestTypes(body);
            inUse.AddRange(types);
            uri = next;
        }
        log.Detail($"{RestApiName(context)} has {inUse.Count} operations naming a request type");
        return inUse;
    }

    // The whole template takes ARM over sixteen minutes, and a write given up sooner leaves no note of what it wrote, so the next is all of them again.
    public static readonly TimeSpan FullWriteLimit = TimeSpan.FromMinutes(30);

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        // The deploy reads it afterwards and says what differs, such as a tool only this branch has.
        if (!context.WritesFrontDoor)
        {
            string left = $"{McpServerName(context)} is left as main last wrote it; main's deploy writes it on the copy before the live eve's";
            log.Detail(left);
            return DeployStepResult.Skipped(left);
        }

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            // A further copy's front door is written before its first deploy has made its function app, so its host is composed, not read.
            string host = context.SharesParents
                ? maas.Providers.FunctionAppRoutes.HostFor(context.CallHandlerName)
                : await DeployDataFactoryPipelines.ResolveFunctionAppHostAsync(http, context, log, cancellationToken);
            string clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken))
                ?? throw new InvalidOperationException(
                    $"No application registration named {context.ApplicationRegistrationName} was found, so the gateway has no audience to ask for a token to. Deploy the Azure Application Registration step.");
            string audience = ApplicationApiExposure.IdentifierUri(clientId);
            string usersGroupId = (context.EveUsersGroupId ?? await DeployEveUsers.ResolveGroupIdAsync(credential, context, cancellationToken))
                ?? throw new InvalidOperationException(
                    $"No security group named {DeployEveUsers.Name(context)} was found, so Eve MCP has no one it may admit. Deploy the Eve Users step.");

            await EnsureNamedValueAsync(http, context, EveOAuth.SigningKeyName(context), EveOAuth.NewSigningKey, secret: true, log, cancellationToken);
            await EnsureNamedValueAsync(http, context, EveOAuth.BlockedName(context), () => EveOAuth.NobodyBlocked, secret: false, log, cancellationToken);
            await EnsureNamedValueAsync(http, context, EveOAuth.AdminsName(context), () => FirstAdmins(_signedInObjectId()), secret: false, log, cancellationToken);
            await EnsureNamedValueAsync(http, context, EveOAuth.AgentsName(context), () => EveOAuth.NobodyBlocked, secret: false, log, cancellationToken);
            // Before the republish check, since the owner can name Hearth's key while the template does not change, and the policy names it.
            await HearthDevice.EnsureKeyAsync(http, context, log, cancellationToken);

            // Republishing the whole template takes the tools away for its ten minutes, so an unchanged gateway takes only the page, in seconds.
            string published = Published(context, host, clientId, usersGroupId);
            string? lastPublished = await ReadNamedValueAsync(http, context, PublishedName(context), cancellationToken);
            if (lastPublished == published)
            {
                log.Detail($"{McpServerName(context)} is as last published ({published}); only the web interface's page, with this build's What's New, is published");
                await PublishPageAsync(http, context, log, cancellationToken);
                string unchanged = $"{Endpoint(context)} unchanged; the web interface's page published for build {_build() ?? "unknown"}";
                log.Success(unchanged);
                return DeployStepResult.Ok(unchanged, new Dictionary<string, string> { ["Name"] = McpServerName(context), ["Endpoint"] = Endpoint(context), ["Published"] = published });
            }

            await WriteBetweenNotesAsync(note => WriteNamedValueAsync(http, context, PublishedName(context), note, cancellationToken), published, async () =>
            {
                await RetireToolsAsync(http, context, log, cancellationToken);

                log.Detail($"{RestApiName(context)} calls https://{host}/api/functions as the gateway's identity for {audience}; {McpServerName(context)} offers {string.Join(" and ", ToolNames)} to a member of {DeployEveUsers.Name(context)} signed in to {clientId}");
                // A write to the MCP server itself takes every tool away until the template writes each again, one after another, for about ten
                // minutes, so a server that exists is left alone and only what changed under it is written.
                bool serverExists;
                using (var server = await http.GetAsync(ApisUri(context, McpServerName(context), McpApiVersion), cancellationToken))
                    serverExists = server.StatusCode == HttpStatusCode.OK;
                log.Detail(serverExists ? $"{McpServerName(context)} exists, so it is not written again and its tools stay standing" : $"{McpServerName(context)} does not exist yet, so it is created");
                var parameters = TemplateParameters(context, host, clientId, usersGroupId);
                // The kept types go in before the modules are compared, so a schema that gains one is written.
                var (template, kept) = KeepTypesInUse(ArmTemplateDeployment.ReadEmbedded(TemplateResource), await ReadTypesInUseAsync(http, context, log, cancellationToken));
                if (kept.Count > 0)
                    log.Detail($"Kept for operations this build does not write: {string.Join(", ", kept)}");
                // A server just created has no tools, so every module is written; otherwise only those not as last published.
                var publishedModules = serverExists ? PublishedModules(await ReadNamedValueAsync(http, context, PublishedModulesName(context), cancellationToken), lastPublished) : null;
                var plan = ArmTemplateDeployment.KeepChangedModules(template, parameters, publishedModules);
                log.Detail(plan.Written.Count == plan.Total
                    ? $"all {plan.Total} modules are written"
                    : $"{plan.Written.Count} of {plan.Total} modules changed and are written, the rest are as last published");
                if (plan.Written.Count > 0)
                {
                    parameters[McpServerExistsParameter] = serverExists ? "true" : "false";
                    var body = ArmTemplateDeployment.Body(plan.Template.ToJsonString(), parameters);
                    await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{DeployAzureApiManagement.ServiceName(context)}-mcp-server", body, FullWriteLimit, log, cancellationToken);
                }
                await WriteNamedValueAsync(http, context, PublishedModulesName(context), PublishedModulesValue(published, plan.Digests), cancellationToken);
            });
            await PublishPageAsync(http, context, log, cancellationToken);

            string summary = $"{Endpoint(context)} offers {string.Join(" and ", ToolNames)} to a member of {DeployEveUsers.Name(context)}, signed in by {EveOAuth.Issuer(context)} through Entra for {EveOAuth.AccessTokenDays} days; Claude's connector needs no Client ID";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = McpServerName(context),
                ["Endpoint"] = Endpoint(context),
                ["Tools"] = string.Join(", ", ToolNames),
                ["Calls"] = $"https://{host}/api/functions as the gateway's identity",
                ["Device"] = $"{HearthDevice.RouteUrl(context)} admits only a token signed by {maas.Data.HearthWork.DeviceName}'s key, named in {HearthDevice.KeyNamedValueName(context)}",
                ["Sign-in"] = $"{EveOAuth.Issuer(context)}, through Entra as {clientId}; blocked people are listed in the {EveOAuth.BlockedName(context)} named value",
                ["Admins"] = $"listed in the {EveOAuth.AdminsName(context)} named value; only they reach {string.Join(", ", LexiconToolNames.Concat(BenchmarkToolNames).Append(GetCostToolName).Concat(PriceToolNames).Concat(QueueToolNames).Concat(UserToolNames).Concat(JournalToolNames).Concat(DecisionToolNames).Concat(MetadataToolNames).Concat(ConfigureToolNames).Concat(ModelToolNames).Concat(BenchmarkReadToolNames).Concat(OperationalToolNames).Concat(HearthToolNames).Concat(OwnerPressToolNames).Concat(PhotoToolNames).Append(GetDataSizeToolName).Append(GetFunctionsToolName).Append(FindCodeToolName).Append(ValidateQueryToolName))}"
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{McpServerName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{McpServerName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // The web interface's files alone, the page last, in seconds each, after the tools when they changed and on its own when they did not, so a page change never takes them away.
    private async Task PublishPageAsync(System.Net.Http.HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string template = ArmTemplateDeployment.ReadEmbedded(FileTemplateResource);
        foreach (var file in WebInterface.ServedFiles(context, _build() ?? "", _whatsNew()))
        {
            string policy = file.Policy;
            log.Detail($"the web interface's {file.Name} takes {System.Text.Encoding.UTF8.GetByteCount(policy) / 1024} KB of the {WebInterface.MaxPolicyBytes / 1024} KB a policy may hold");
            var body = ArmTemplateDeployment.Body(template, new Dictionary<string, string>
            {
                ["serviceName"] = DeployAzureApiManagement.ServiceName(context),
                ["namePrefix"] = context.PermanentPrefix,
                ["fileName"] = file.Name,
                ["address"] = file.Address,
                ["policy"] = policy
            });
            await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{DeployAzureApiManagement.ServiceName(context)}-web-interface-{file.Name}", body, TimeSpan.FromMinutes(5), log, cancellationToken);
        }
    }
}
