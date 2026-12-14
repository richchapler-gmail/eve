using Azure.Core;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// After a run, the instance asked from outside as a caller would ask it: the gateway's sign-in discovery and its web page answer anonymously,
// the function app answers at all, and Data Explorer holds every table the schema declares. Each line says what was asked and what came back.
public static class CheckHealth
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<int> RunAsync(TokenCredential credential, DeployContext context)
    {
        int failed = 0;

        async Task AskAsync(string what, string url, Func<int, bool> healthy)
        {
            int status;
            try
            {
                using var response = await Http.GetAsync(url);
                status = (int)response.StatusCode;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                status = 0;
            }

            bool ok = healthy(status);
            if (!ok)
                failed++;
            Console.WriteLine(ok ? $"Healthy: {what}, {status}" : $"::error title=Health::{what} answered {(status == 0 ? "nothing" : status.ToString())}");
        }

        await AskAsync("the MCP server's sign-in discovery", DeployApiManagementMcpServer.ProtectedResourceUrl(context), status => status == 200);
        await AskAsync("the web interface page", WebInterface.Url(context), status => status == 200);
        // The functions refuse a caller with no token, which is the answer of a host that is up.
        await AskAsync("the function app", $"https://{context.CallHandlerName}.azurewebsites.net/api/functions", status => status is > 0 and < 500);

        try
        {
            var located = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None);
            if (located is not { } database)
                throw new InvalidOperationException($"{DeployAzureDataExplorer.ClusterName(context)} has no database");
            var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
            string answer = await client.ShowAsync(".show tables | count", CancellationToken.None);
            string count = System.Text.RegularExpressions.Regex.Match(answer, @"""Rows"":\[\[(\d+)\]\]").Groups[1].Value;
            int declared = DataExplorerTables.Tables().Count;
            bool ok = int.TryParse(count, out int held) && held >= declared;
            if (!ok)
                failed++;
            Console.WriteLine(ok
                ? $"Healthy: Data Explorer {database.DatabaseName} holds {held} tables of the {declared} declared"
                : $"::error title=Health::Data Explorer {database.DatabaseName} holds {(count.Length == 0 ? "an unreadable count of" : count)} tables of the {declared} declared");
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine($"::error title=Health::Data Explorer did not answer: {OneLine(ex.Message)}");
        }

        Console.WriteLine(failed == 0 ? $"Health: {context.PermanentPrefix} answers" : $"Health: {failed} not answering");
        return failed == 0 ? 0 : 1;
    }

    private static string OneLine(string? text) => (text ?? "nothing").ReplaceLineEndings(" ").Trim();

    private sealed class SilentLog : IDeployStepLog
    {
        public void Step(string message) { }
        public void Detail(string message) { }
        public void Success(string message) { }
        public void Error(string message) => Console.WriteLine($"Data Explorer: {message}");
    }
}
