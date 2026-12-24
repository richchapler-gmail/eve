using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text.Json;

namespace maas.Deploy;

// The gateway as Eve MCP's own sign-in server: Entra says who you are, Eve Users says whether you may come in, and the gateway issues the token Claude holds.
// decision-the-gateway-signs-claude-in-with-its-own-token
public static class EveOAuth
{
    // Every name the gateway holds for the sign-in is the deployment's prefix and its part, so a deployment under another prefix holds its own.
    public static string ApiName(DeployContext context) => $"{context.PermanentPrefix}-oauth";
    public static string Path(DeployContext context) => ApiName(context);

    // Secret named values the policies read; made once by the deploy and never rewritten, since a new key signs everyone out.
    public static string SigningKeyName(DeployContext context) => $"{context.PermanentPrefix}-oauth-signing-key";
    public static string BlockedName(DeployContext context) => $"{context.PermanentPrefix}-oauth-blocked";

    // Who may load a lexicon through the MCP tools: object ids, comma-separated, seeded with whoever first deployed it and the owner's to edit in the portal.
    public static string AdminsName(DeployContext context) => $"{context.PermanentPrefix}-oauth-admins";

    // The accounts eve's developers, testers and managers sign in with, each its object id, an equals sign and its name, such as Cost Manager; the owner's to edit in the portal.
    public static string AgentsName(DeployContext context) => $"{context.PermanentPrefix}-oauth-agents";

    // The name of the developer, tester or manager whose account signed in, read from the token the gateway checked, and nothing for everybody else.
    // decision-eves-own-sign-in-with-the-least-each-needs
    public static string AgentExpression(DeployContext context, string tokenVariable)
        => Expression(Multi(
                $"string person = ((Jwt)context.Variables[{Quote(tokenVariable)}]).Claims.GetValueOrDefault(\"oid\", \"\");",
                $"foreach (string agent in \"{{{{{AgentsName(context)}}}}}\".Split(',')) {{ string[] parts = agent.Split('='); if (person.Length > 0 && parts.Length == 2 && parts[0].Trim() == person) {{ return parts[1].Trim(); }} }}",
                "return \"\";"));

    // "true" for a person on the admins list and "false" for anyone else, read from the token the gateway checked.
    public static string AdminExpression(DeployContext context, string tokenVariable)
        => Expression(Multi(
                $"string person = ((Jwt)context.Variables[{Quote(tokenVariable)}]).Claims.GetValueOrDefault(\"oid\", \"\");",
                $"foreach (string admin in \"{{{{{AdminsName(context)}}}}}\".Split(',')) {{ if (person.Length > 0 && admin.Trim() == person) {{ return \"true\"; }} }}",
                "return \"false\";"));

    // Where the sign-in that made this token began, eve's web page or a chat; a token from before the claim counts as a chat's.
    // decision-four-actions-start-only-from-a-press-on-the-web-page
    public static string SignedInFromExpression(string tokenVariable)
        => Expression($"((Jwt)context.Variables[{Quote(tokenVariable)}]).Claims.GetValueOrDefault({Quote(maas.Data.OwnerPress.SignedInFromClaim)}, {Quote(maas.Data.OwnerPress.FromChat)})");

    // A comma list of object ids refused a token and refused at the door; "none" while nobody is.
    public const string NobodyBlocked = "none";

    // The gateway's operations under Path, each answered wholly by its policy; Claude finds them through the metadata, under both addresses clients try.
    public static IReadOnlyList<string> OperationNames(DeployContext context)
        => new[] { "register", "authorize", "callback", "token", "local-metadata" }.Select(part => $"{ApiName(context)}-{part}").ToArray();

    // 32 random bytes, base64, as validate-jwt reads a symmetric key and the policies' HMAC is keyed.
    public static string NewSigningKey() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public static string Scope(DeployContext context) => context.PermanentPrefix;
    public const int AccessTokenDays = 30;
    public const int RefreshTokenDays = 180;

    // Long enough to sign in through Entra and come back; a flow or a code older than this is refused.
    private const int FlowSeconds = 900;
    private const int CodeSeconds = 300;

    public static string Issuer(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{Path(context)}";

    public static string CallbackUrl(DeployContext context) => $"{Issuer(context)}/callback";

    // The same address from Eve MCP's own, for the registration step, which knows the endpoint rather than the context.
    // The prefix is read back from the endpoint's own path, "{prefix}-mcp/mcp".
    public static string CallbackFromMcpEndpoint(string mcpEndpoint)
    {
        var uri = new Uri(mcpEndpoint);
        string server = uri.Segments.Length > 1 ? uri.Segments[1].TrimEnd('/') : string.Empty;
        string prefix = server.EndsWith("-mcp", StringComparison.Ordinal) ? server[..^4] : server;
        return $"{uri.GetLeftPart(UriPartial.Authority)}/{prefix}-oauth/callback";
    }

    public static string MetadataJson(DeployContext context) => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["issuer"] = Issuer(context),
        ["authorization_endpoint"] = $"{Issuer(context)}/authorize",
        ["token_endpoint"] = $"{Issuer(context)}/token",
        ["registration_endpoint"] = $"{Issuer(context)}/register",
        ["response_types_supported"] = new[] { "code" },
        ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
        ["code_challenge_methods_supported"] = new[] { "S256" },
        ["token_endpoint_auth_methods_supported"] = new[] { "none" },
        ["scopes_supported"] = new[] { Scope(context) }
    });

    public static string MetadataPolicy(DeployContext context)
        => Policy("<return-response><set-status code=\"200\" reason=\"OK\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/json</value></set-header>"
            + $"<set-body>{SecurityElement.Escape(MetadataJson(context))}</set-body></return-response>");

    // Any client may register, since the client is not who is trusted: the person is, at Entra, and only Claude's own callbacks are ever redirected to.
    public static string RegisterPolicy(DeployContext context)
        => Policy("<return-response><set-status code=\"201\" reason=\"Created\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/json</value></set-header>"
            + "<set-body>" + Expression(Multi(
                "JObject asked = new JObject();",
                "try { asked = JObject.Parse(context.Request.Body.As<string>(preserveContent: true) ?? \"{}\"); } catch (Exception) { }",
                "JObject answer = new JObject();",
                $"answer[\"client_id\"] = \"{context.PermanentPrefix}-claude\";",
                $"answer[\"client_id_issued_at\"] = {Now};",
                "answer[\"redirect_uris\"] = asked[\"redirect_uris\"] ?? new JArray();",
                "answer[\"client_name\"] = asked[\"client_name\"] ?? \"Claude\";",
                "answer[\"token_endpoint_auth_method\"] = \"none\";",
                "answer[\"grant_types\"] = new JArray(\"authorization_code\", \"refresh_token\");",
                "answer[\"response_types\"] = new JArray(\"code\");",
                "return answer.ToString(Newtonsoft.Json.Formatting.None);")) + "</set-body></return-response>");

    // Claude's request, or the web interface's, is checked and carried through Entra in a signed state, with this leg's PKCE verifier derived from it, so the gateway keeps nothing.
    // APIM hands query values over still percent-encoded, so each is decoded before it is compared or carried.
    // Where the gateway's sign-in may send a person back to: Claude's connector, and the web interface the gateway serves itself.
    public static IReadOnlyList<string> RedirectUris(DeployContext context)
        => [.. ApplicationApiExposure.ClaudeConnectorRedirectUris, WebInterface.Url(context)];

    public static string AuthorizePolicy(DeployContext context, string clientId)
    {
        string allowed = string.Join(" || ", RedirectUris(context).Select(uri => $"redirect == {Quote(uri)}"));

        return Policy("<set-variable name=\"authorizeLocation\" value=\"" + Expression(Multi(
                "var query = context.Request.Url.Query;",
                "string redirect = System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"redirect_uri\", \"\"));",
                "string challenge = System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"code_challenge\", \"\"));",
                $"if (!({allowed})) {{ return \"\"; }}",
                "if (challenge.Length == 0 || System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"code_challenge_method\", \"\")) != \"S256\") { return \"\"; }",
                "string nonce = Guid.NewGuid().ToString(\"N\");",
                "JObject flow = new JObject();",
                "flow[\"r\"] = redirect;",
                "flow[\"s\"] = System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"state\", \"\"));",
                "flow[\"c\"] = challenge;",
                "flow[\"n\"] = nonce;",
                $"flow[\"x\"] = {Now} + {FlowSeconds};",
                Sign(context, "flow.ToString(Newtonsoft.Json.Formatting.None)", "signedFlow"),
                $"string verifier = {Base64Url(Hmac(context, "Encoding.UTF8.GetBytes(\"verifier:\" + nonce)"))};",
                $"string entraChallenge = {Base64Url("System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(verifier))")};",
                $"return {Quote(EntraAuthorizeUrl(context, clientId))} + \"&state=\" + signedFlow + \"&code_challenge=\" + entraChallenge + \"&code_challenge_method=S256\";"))
            + "\" />"
            + Refuse("@(((string)context.Variables[\"authorizeLocation\"]).Length == 0)", 400, "Bad Request", "This sign-in did not come from Claude's connector.")
            + "<return-response><set-status code=\"302\" reason=\"Found\" />"
            + "<set-header name=\"Location\" exists-action=\"override\"><value>" + Expression("(string)context.Variables[\"authorizeLocation\"]") + "</value></set-header>"
            + "</return-response>");
    }

    // Entra's answer comes back here: the code is redeemed as the same public client Claude used before, Eve Users is checked in the token's groups,
    // and Claude is sent back with the gateway's own code, bound to Claude's PKCE challenge.
    public static string CallbackPolicy(DeployContext context, string clientId, string usersGroupId)
        => Policy("<set-variable name=\"flow\" value=\"" + Expression(Multi(
                "var query = context.Request.Url.Query;",
                "if (System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"error\", \"\")).Length > 0 || System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"code\", \"\")).Length == 0) { return \"\"; }",
                Verify(context, "System.Net.WebUtility.UrlDecode(query.GetValueOrDefault(\"state\", \"\"))", "flowJson"),
                "if (flowJson == null) { return \"\"; }",
                $"if ((long)JObject.Parse(flowJson)[\"x\"] < {Now}) {{ return \"\"; }}",
                "return flowJson;"))
            + "\" />"
            + Refuse("@(((string)context.Variables[\"flow\"]).Length == 0)", 400, "Bad Request", "This sign-in expired or was refused. Start it again from Claude.")
            + "<send-request mode=\"new\" response-variable-name=\"entraToken\" timeout=\"30\" ignore-error=\"true\">"
            + $"<set-url>https://login.microsoftonline.com/{context.TenantId}/oauth2/v2.0/token</set-url>"
            + "<set-method>POST</set-method>"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/x-www-form-urlencoded</value></set-header>"
            + "<set-body>" + Expression(Multi(
                "JObject flow = JObject.Parse((string)context.Variables[\"flow\"]);",
                $"string verifier = {Base64Url(Hmac(context, "Encoding.UTF8.GetBytes(\"verifier:\" + (string)flow[\"n\"])"))};",
                $"return \"grant_type=authorization_code&client_id={clientId}&code=\" + System.Net.WebUtility.UrlEncode(System.Net.WebUtility.UrlDecode(context.Request.Url.Query.GetValueOrDefault(\"code\", \"\")))"
                    + $" + \"&redirect_uri=\" + System.Net.WebUtility.UrlEncode({Quote(CallbackUrl(context))})"
                    + $" + \"&scope=\" + System.Net.WebUtility.UrlEncode({Quote(EntraScope(context))})"
                    + " + \"&code_verifier=\" + verifier;"))
            + "</set-body></send-request>"
            + "<set-variable name=\"person\" value=\"" + Expression(Multi(
                "IResponse response = context.Variables.GetValueOrDefault<IResponse>(\"entraToken\");",
                "if (response == null || response.StatusCode != 200) { return \"\"; }",
                "JObject issued = response.Body.As<JObject>(preserveContent: true);",
                "string[] parts = ((string)issued[\"access_token\"] ?? \"\").Split('.');",
                "if (parts.Length < 2) { return \"\"; }",
                $"JObject claims = JObject.Parse(Encoding.UTF8.GetString({FromBase64Url("parts[1]")}));",
                "JArray groups = claims[\"groups\"] as JArray;",
                "bool member = false;",
                $"if (groups != null) {{ foreach (JToken group in groups) {{ if ((string)group == {Quote(usersGroupId)}) {{ member = true; }} }} }}",
                "if (!member) { return \"\"; }",
                "return (string)claims[\"oid\"] ?? \"\";"))
            + "\" />"
            // The person's name and sign-in address from the same token, carried into the gateway's so a page can say who is signed in.
            + "<set-variable name=\"profile\" value=\"" + Expression(Multi(
                "IResponse response = context.Variables.GetValueOrDefault<IResponse>(\"entraToken\");",
                "JObject profile = new JObject();",
                "if (response == null || response.StatusCode != 200) { return profile.ToString(Newtonsoft.Json.Formatting.None); }",
                "string[] parts = ((string)response.Body.As<JObject>(preserveContent: true)[\"access_token\"] ?? \"\").Split('.');",
                "if (parts.Length < 2) { return profile.ToString(Newtonsoft.Json.Formatting.None); }",
                $"JObject claims = JObject.Parse(Encoding.UTF8.GetString({FromBase64Url("parts[1]")}));",
                "profile[\"n\"] = (string)claims[\"name\"] ?? \"\";",
                "profile[\"e\"] = (string)claims[\"preferred_username\"] ?? (string)claims[\"upn\"] ?? (string)claims[\"email\"] ?? (string)claims[\"unique_name\"] ?? \"\";",
                "return profile.ToString(Newtonsoft.Json.Formatting.None);"))
            + "\" />"
            + Refuse("@(((string)context.Variables[\"person\"]).Length == 0)", 403, "Forbidden", "This account is not one of Eve's users, or Entra refused the sign-in.")
            + "<return-response><set-status code=\"302\" reason=\"Found\" />"
            + "<set-header name=\"Location\" exists-action=\"override\"><value>" + Expression(Multi(
                "JObject flow = JObject.Parse((string)context.Variables[\"flow\"]);",
                "JObject held = new JObject();",
                "held[\"k\"] = \"code\";",
                "held[\"o\"] = (string)context.Variables[\"person\"];",
                "JObject profile = JObject.Parse((string)context.Variables[\"profile\"]);",
                "held[\"n\"] = (string)profile[\"n\"] ?? \"\";",
                "held[\"e\"] = (string)profile[\"e\"] ?? \"\";",
                "held[\"c\"] = (string)flow[\"c\"];",
                // Read from the address the code is sent to, inside the signed state, so a chat's sign-in cannot say it is the page's.
                $"held[\"f\"] = (string)flow[\"r\"] == {Quote(WebInterface.Url(context))} ? {Quote(maas.Data.OwnerPress.FromPage)} : {Quote(maas.Data.OwnerPress.FromChat)};",
                $"held[\"x\"] = {Now} + {CodeSeconds};",
                Sign(context, "held.ToString(Newtonsoft.Json.Formatting.None)", "signedCode"),
                "string redirect = (string)flow[\"r\"];",
                "return redirect + (redirect.Contains(\"?\") ? \"&\" : \"?\") + \"code=\" + signedCode + \"&state=\" + System.Net.WebUtility.UrlEncode((string)flow[\"s\"]);"))
            + "</value></set-header></return-response>");

    // The gateway's code for a token, PKCE-checked, or a refresh token for a new one; either way a person on the blocked list gets nothing.
    public static string TokenPolicy(DeployContext context, string usersGroupId)
        => Policy("<set-variable name=\"tokenResponse\" value=\"" + Expression(Multi(
                "string body = context.Request.Body.As<string>(preserveContent: true) ?? \"\";",
                "var form = new Dictionary<string, string>();",
                "foreach (string pair in body.Split('&')) { int at = pair.IndexOf('='); if (at > 0) { form[System.Net.WebUtility.UrlDecode(pair.Substring(0, at))] = System.Net.WebUtility.UrlDecode(pair.Substring(at + 1)); } }",
                "string grant = form.ContainsKey(\"grant_type\") ? form[\"grant_type\"] : \"\";",
                "if (grant != \"authorization_code\" && grant != \"refresh_token\") { return \"{\\\"error\\\":\\\"unsupported_grant_type\\\"}\"; }",
                "string presented = grant == \"refresh_token\" ? (form.ContainsKey(\"refresh_token\") ? form[\"refresh_token\"] : \"\") : (form.ContainsKey(\"code\") ? form[\"code\"] : \"\");",
                Verify(context, "presented", "heldJson"),
                "if (heldJson == null) { return \"{\\\"error\\\":\\\"invalid_grant\\\"}\"; }",
                "JObject held = JObject.Parse(heldJson);",
                $"long now = {Now};",
                "if ((long)held[\"x\"] < now) { return \"{\\\"error\\\":\\\"invalid_grant\\\"}\"; }",
                "string kind = (string)held[\"k\"];",
                "if (grant == \"authorization_code\" && kind != \"code\") { return \"{\\\"error\\\":\\\"invalid_grant\\\"}\"; }",
                "if (grant == \"refresh_token\" && kind != \"refresh\") { return \"{\\\"error\\\":\\\"invalid_grant\\\"}\"; }",
                "if (grant == \"authorization_code\") {",
                "string verifier = form.ContainsKey(\"code_verifier\") ? form[\"code_verifier\"] : \"\";",
                $"string challenge = {Base64Url("System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(verifier))")};",
                "if (challenge != (string)held[\"c\"]) { return \"{\\\"error\\\":\\\"invalid_grant\\\"}\"; }",
                "}",
                "string person = (string)held[\"o\"];",
                $"foreach (string blocked in \"{{{{{BlockedName(context)}}}}}\".Split(',')) {{ if (blocked.Trim() == person) {{ return \"{{\\\"error\\\":\\\"invalid_grant\\\"}}\"; }} }}",
                $"string header = {Base64Url("Encoding.UTF8.GetBytes(\"{\\\"alg\\\":\\\"HS256\\\",\\\"typ\\\":\\\"JWT\\\"}\")")};",
                "JObject claims = new JObject();",
                $"claims[\"iss\"] = {Quote(Issuer(context))};",
                $"claims[\"aud\"] = {Quote(DeployApiManagementMcpServer.Endpoint(context))};",
                "claims[\"sub\"] = person;",
                "claims[\"oid\"] = person;",
                "claims[\"name\"] = (string)held[\"n\"] ?? \"\";",
                "claims[\"email\"] = (string)held[\"e\"] ?? \"\";",
                $"string from = (string)held[\"f\"] ?? {Quote(maas.Data.OwnerPress.FromChat)};",
                $"claims[{Quote(maas.Data.OwnerPress.SignedInFromClaim)}] = from;",
                $"claims[\"groups\"] = new JArray({Quote(usersGroupId)});",
                $"claims[\"scp\"] = {Quote(Scope(context))};",
                "claims[\"iat\"] = now;",
                "claims[\"nbf\"] = now;",
                $"claims[\"exp\"] = now + {AccessTokenDays * 86400L};",
                $"string unsigned = header + \".\" + {Base64Url("Encoding.UTF8.GetBytes(claims.ToString(Newtonsoft.Json.Formatting.None))")};",
                $"string access = unsigned + \".\" + {Base64Url(Hmac(context, "Encoding.UTF8.GetBytes(unsigned)"))};",
                "JObject refresh = new JObject();",
                "refresh[\"k\"] = \"refresh\";",
                "refresh[\"o\"] = person;",
                "refresh[\"n\"] = (string)held[\"n\"] ?? \"\";",
                "refresh[\"e\"] = (string)held[\"e\"] ?? \"\";",
                "refresh[\"f\"] = from;",
                $"refresh[\"x\"] = now + {RefreshTokenDays * 86400L};",
                Sign(context, "refresh.ToString(Newtonsoft.Json.Formatting.None)", "signedRefresh"),
                "JObject answer = new JObject();",
                "answer[\"access_token\"] = access;",
                "answer[\"token_type\"] = \"Bearer\";",
                $"answer[\"expires_in\"] = {AccessTokenDays * 86400L};",
                "answer[\"refresh_token\"] = signedRefresh;",
                $"answer[\"scope\"] = {Quote(Scope(context))};",
                "return answer.ToString(Newtonsoft.Json.Formatting.None);"))
            + "\" />"
            + "<choose><when condition=\"" + Expression("((string)context.Variables[\"tokenResponse\"]).Contains(\"\\\"error\\\"\")") + "\">"
            + "<return-response><set-status code=\"400\" reason=\"Bad Request\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/json</value></set-header>"
            + "<set-body>" + Expression("(string)context.Variables[\"tokenResponse\"]") + "</set-body></return-response></when></choose>"
            + "<return-response><set-status code=\"200\" reason=\"OK\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>application/json</value></set-header>"
            + "<set-header name=\"Cache-Control\" exists-action=\"override\"><value>no-store</value></set-header>"
            + "<set-body>" + Expression("(string)context.Variables[\"tokenResponse\"]") + "</set-body></return-response>");

    // The check at Eve MCP and again at Eve Functions: the gateway's own signature, its issuer and audience, and Eve Users in the groups it minted.
    public static string TokenCheck(DeployContext context, string usersGroupId, string tokenSource, string outputVariable)
        => $"<validate-jwt {tokenSource} failed-validation-httpcode=\"401\" failed-validation-error-message=\"Unauthorized\" require-expiration-time=\"true\" output-token-variable-name=\"{outputVariable}\">"
            + $"<issuer-signing-keys><key>{{{{{SigningKeyName(context)}}}}}</key></issuer-signing-keys>"
            + $"<audiences><audience>{DeployApiManagementMcpServer.Endpoint(context)}</audience></audiences>"
            + $"<issuers><issuer>{Issuer(context)}</issuer></issuers>"
            + $"<required-claims><claim name=\"groups\" match=\"any\"><value>{usersGroupId}</value></claim></required-claims>"
            + "</validate-jwt>";

    // Refused at the door too, so blocking someone takes effect before their token runs out.
    public static string BlockedCheck(DeployContext context, string outputVariable)
        => "<choose><when condition=\"" + Expression(Multi(
                $"string person = ((Jwt)context.Variables[{Quote(outputVariable)}]).Claims.GetValueOrDefault(\"oid\", \"\");",
                $"foreach (string blocked in \"{{{{{BlockedName(context)}}}}}\".Split(',')) {{ if (blocked.Trim() == person) {{ return true; }} }}",
                "return false;"))
            + "\"><return-response><set-status code=\"401\" reason=\"Unauthorized\" /></return-response></when></choose>";

    // Asked of Entra for the person's oid and groups only; the token is read once at the callback and never handed on.
    public static string EntraScope(DeployContext context) => $"openid profile {DeployApiManagementMcpServer.SignInScope(context)}";

    private static string EntraAuthorizeUrl(DeployContext context, string clientId)
        => $"https://login.microsoftonline.com/{context.TenantId}/oauth2/v2.0/authorize?client_id={clientId}&response_type=code&response_mode=query"
            + $"&redirect_uri={Uri.EscapeDataString(CallbackUrl(context))}&scope={Uri.EscapeDataString(EntraScope(context))}&prompt=select_account";

    private static string Policy(string inbound)
        => "<policies><inbound><base />" + inbound + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    private static string Refuse(string condition, int status, string reason, string message)
        => $"<choose><when condition=\"{SecurityElement.Escape(condition)}\"><return-response><set-status code=\"{status}\" reason=\"{reason}\" />"
            + "<set-header name=\"Content-Type\" exists-action=\"override\"><value>text/plain</value></set-header>"
            + $"<set-body>{SecurityElement.Escape(message)}</set-body></return-response></when></choose>";

    // A policy expression, escaped for XML, so the C# inside it may hold quotes, ampersands and angle brackets.
    private static string Expression(string code)
        => SecurityElement.Escape(code.StartsWith("{", StringComparison.Ordinal) ? "@" + code : "@(" + code + ")")!;

    private static string Multi(params string[] statements) => "{ " + string.Join(" ", statements) + " }";

    // APIM reads "//" in an expression as a comment to the end of the line, even inside a string, so an address is written "https:/" + "/host".
    private static string Quote(string text) => JsonSerializer.Serialize(text).Replace("//", "/\" + \"/", StringComparison.Ordinal);

    private const string Now = "(long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds";

    private static string Hmac(DeployContext context, string bytes)
        => $"new System.Security.Cryptography.HMACSHA256(Convert.FromBase64String(\"{{{{{SigningKeyName(context)}}}}}\")).ComputeHash({bytes})";

    private static string Base64Url(string bytes)
        => $"Convert.ToBase64String({bytes}).TrimEnd('=').Replace('+', '-').Replace('/', '_')";

    private static string FromBase64Url(string text)
        => $"Convert.FromBase64String({text}.Replace('-', '+').Replace('_', '/') + new string('=', (4 - {text}.Length % 4) % 4))";

    // The payload, base64url, a dot and its HMAC: tamper with either and Verify answers null.
    private static string Sign(DeployContext context, string json, string output)
        => $"string {output}Body = {Base64Url($"Encoding.UTF8.GetBytes({json})")}; "
            + $"string {output} = {output}Body + \".\" + {Base64Url(Hmac(context, $"Encoding.UTF8.GetBytes({output}Body)"))};";

    private static string Verify(DeployContext context, string signed, string output)
        => $"string {output} = null; "
            + $"string[] {output}Parts = ({signed} ?? \"\").Split('.'); "
            + $"if ({output}Parts.Length == 2 && {Base64Url(Hmac(context, $"Encoding.UTF8.GetBytes({output}Parts[0])"))} == {output}Parts[1]) "
            + $"{{ {output} = Encoding.UTF8.GetString({FromBase64Url($"{output}Parts[0]")}); }}";
}
