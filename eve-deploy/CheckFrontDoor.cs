using System.Net;
using System.Text;
using Azure.Core;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// A test copy's front door used once, just after main wrote it and before the live eve's is touched, since a branch's try may not write it: every
// tool this build offers is there, a chat with no sign-in is told where to get one, and the web page is this build's.
// decision-main-writes-every-copys-front-door
public static class CheckFrontDoor
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<int> RunAsync()
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        if (DeployAll.WaitsOnThePerson(context))
            return 0;

        IDeployStep[] rows = [new DeployApiManagementMcpServer(_ => credential), new DeployApiManagementJobServer(_ => credential)];
        string? root = ReleaseNotes.Root();
        var problems = await ProblemsAsync(
            context,
            WebInterface.ServedFiles(context, ReleaseNotes.Build(root) ?? "", ReleaseNotes.WhatsNew(root))[^1].Body,
            [.. rows.Select(row => (Func<Task<DeployStepPresence>>)(() => DeployProbe.GuardAsync(() => row.CheckAsync(context, CancellationToken.None))))],
            AskWithNoSignInAsync,
            url => Http.GetStringAsync(url),
            TimeSpan.FromSeconds(10));

        foreach (string problem in problems)
            Console.WriteLine($"::error title=Front Door::{problem.ReplaceLineEndings(" ")}");
        string verdict = Verdict(context, problems);
        Console.WriteLine(verdict);
        await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(problems.Count == 0 ? LogLevels.Info : LogLevels.Error, verdict)]);
        return problems.Count == 0 ? 0 : 1;
    }

    public static string Verdict(DeployContext context, IReadOnlyList<string> problems)
        => problems.Count == 0
            ? $"Front door of {context.PermanentPrefix}: used and working, {DeployApiManagementMcpServer.ToolNames.Count} tools and the web page"
            : $"Front door of {context.PermanentPrefix}: {problems.Count} not working, so the live eve keeps hers: {string.Join("; ", problems)}";

    // What a chat and a browser would find wrong, none when it works; asked again for a while, since the gateway takes some seconds to serve what was
    // just written to it.
    public static async Task<IReadOnlyList<string>> ProblemsAsync(
        DeployContext context, string page, IReadOnlyList<Func<Task<DeployStepPresence>>> rows, Func<string, Task<HttpStatusCode>> askWithNoSignIn,
        Func<string, Task<string>> read, TimeSpan wait, int tries = 6)
    {
        for (int attempt = 1; ; attempt++)
        {
            var problems = new List<string>();
            foreach (var presence in await Task.WhenAll(rows.Select(row => row())))
                if (presence.State != DeployStepPresenceState.Exists)
                    problems.Add(presence.Detail);

            await AskAsync("the tools' address", async () =>
            {
                // Any other answer leaves a chat with no way to sign in, or lets it in without.
                var status = await askWithNoSignIn(DeployApiManagementMcpServer.Endpoint(context));
                return status == HttpStatusCode.Unauthorized ? null : $"the tools' address answered {(int)status} to a chat with no sign-in, not 401";
            });
            await AskAsync("the sign-in discovery", async () =>
                (await read(DeployApiManagementMcpServer.ProtectedResourceUrl(context))).Contains(EveOAuth.Issuer(context), StringComparison.Ordinal)
                    ? null : "the sign-in discovery does not name where to sign in");

            string home = WebInterface.Url(context);
            await AskAsync("the web page", async () => WebInterface.ContentHash(await read(home)) == WebInterface.ContentHash(page) ? null : "the web page is not this build's");
            problems.AddRange(await WebInterface.FileProblemsAsync(home, read, TimeSpan.Zero, tries: 1));

            if (problems.Count == 0 || attempt >= tries)
                return problems;
            await Task.Delay(wait);

            async Task AskAsync(string what, Func<Task<string?>> ask)
            {
                try
                {
                    if (await ask() is { } problem)
                        problems.Add(problem);
                }
                catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException)
                {
                    problems.Add($"{what} did not answer: {FailureChain.Describe(failure)}");
                }
            }
        }
    }

    // The first thing any chat sends, before it has a sign-in.
    private static async Task<HttpStatusCode> AskWithNoSignInAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"eve-deploy","version":"1"}}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        using var response = await Http.SendAsync(request);
        return response.StatusCode;
    }
}
