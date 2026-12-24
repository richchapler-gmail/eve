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
        bool up = true;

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
            up &= ok;
            if (!ok)
                failed++;
            Console.WriteLine(ok ? $"Healthy: {what}, {status}" : $"::error title=Health::{what} answered {(status == 0 ? "nothing" : status.ToString())}");
        }

        await AskAsync("the MCP server's sign-in discovery", DeployApiManagementMcpServer.ProtectedResourceUrl(context), status => status == 200);
        await AskAsync("the web interface page", WebInterface.Url(context), status => status == 200);
        // A browser refuses a borrowed file whose bytes are not the ones checked and the page then stands without it, so the try on test finds it first;
        // one that cannot be reached says nothing about eve and fails nothing. decision-borrowed-code-is-refused-unless-it-is-the-copy-checked
        foreach (var file in WebInterface.BorrowedFiles)
        {
            try
            {
                string served = WebInterface.IntegrityOf(await Http.GetByteArrayAsync(file.Url));
                bool same = served == file.Integrity;
                if (!same)
                    failed++;
                Console.WriteLine(same ? $"Healthy: {file.Url} is the copy checked" : $"::error title=Health::{file.Url} is not the copy checked, served {served}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Console.WriteLine($"::notice title=Health::{file.Url} could not be read: {OneLine(ex.Message)}");
            }
        }
        // The functions refuse a caller with no token, which is the answer of a host that is up.
        await AskAsync("the function app", $"https://{context.CallHandlerName}.azurewebsites.net/api/functions", status => status is > 0 and < 500);

        // Every question from here on reads Data Explorer, so one the nightly stop has caught is waited for first.
        await DeployAll.ResumeAsync(credential, context, new HealthLog());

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

        // The test copy also learns, beside its other questions since a run takes up to a minute or two; prod's own trigger does it there.
        // decision-a-test-deploy-makes-the-test-copy-learn
        bool test = string.Equals(Environment.GetEnvironmentVariable("EVE_DEPLOY_INSTANCE"), "test", StringComparison.OrdinalIgnoreCase);
        var learning = test
            ? RunThroughFactoryAsync(credential, context, DeployDataFactoryMedallionPipeline.PipelineName(context), "was made to learn", TestInstanceUse.JudgeLearning)
            : Task.FromResult(0);

        if (test)
            failed += await UseAsync(credential, context);

        failed += await RunThroughFactoryAsync(credential, context, DeployDataFactoryAskPipeline.PipelineName(context), "was asked a question", TestInstanceUse.JudgeRun);
        failed += await learning;

        // Kept in Logs for the page's In Flight, which has no other sight of the test copy: decision-the-test-copys-last-try-is-a-line-in-logs
        if (test && TestInstanceUse.TryLine(context.PermanentPrefix, Environment.GetEnvironmentVariable("EVE_DEPLOY_ROWS"), up, failed,
                Environment.GetEnvironmentVariable("EVE_DEPLOY_CHANGE")) is { } line)
        {
            Console.WriteLine(line);
            await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(maas.Data.LogLevels.Info, line)]);
        }

        Console.WriteLine(failed == 0 ? $"Health: {context.PermanentPrefix} answers" : $"Health: {failed} not answering");
        return failed == 0 ? 0 : 1;
    }

    // Every instance is asked one question by its own factory, prod above all, since the deploy identity may not call prod.
    // decision-the-factory-asks-the-live-eve-after-each-deploy
    private static async Task<int> RunThroughFactoryAsync(TokenCredential credential, DeployContext context, string pipelineName, string what,
        Func<string?, string, IReadOnlyList<maas.Data.DataFactoryActivityRun>, (TestInstanceUse.Outcome Outcome, string Detail)> judge)
    {
        const int tries = 2;
        for (int attempt = 1; ; attempt++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (outcome, detail) = (TestInstanceUse.Outcome.Failed, string.Empty);
            try
            {
                using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), CancellationToken.None);
                string factoryId = DeployDataFactoryPipelines.FactoryId(context);
                var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(
                    http, factoryId, pipelineName, [], CancellationToken.None, window: FactoryRunWindow);
                var activities = status == "Succeeded"
                    ? await DeployDataFactoryPipelines.ReadActivityRunsAsync(http, factoryId, runId, DateTimeOffset.UtcNow, CancellationToken.None)
                    : [];
                (outcome, detail) = judge(status, message, activities);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                detail = OneLine(ex.Message);
            }

            string elapsed = $"{watch.Elapsed.TotalSeconds:0}s";
            if (outcome == TestInstanceUse.Outcome.Answered)
            {
                Console.WriteLine($"Healthy: {context.PermanentPrefix} {what} and answered, {detail}, {elapsed}");
                return 0;
            }

            // A cluster still waking fails the first run and answers the second.
            if (attempt < tries)
            {
                Console.WriteLine($"{context.PermanentPrefix} {what}: {detail}, {elapsed}; asking once more");
                if (!await DeployAll.ResumeAsync(credential, context, new HealthLog()))
                    await Task.Delay(TimeSpan.FromSeconds(30));
                continue;
            }

            Console.WriteLine($"::error title=Health::{context.PermanentPrefix} {what} and answered {detail}, {elapsed}");
            return 1;
        }
    }

    // refine_chunks answers within App Service's 230 seconds, and the factory takes a little on either side of it.
    private static readonly TimeSpan FactoryRunWindow = TimeSpan.FromMinutes(5);

    // Test is used and not only deployed: the calls a chat makes, as the deploy identity, each timed. decision-a-test-deploy-uses-test-not-only-deploys-it
    private static async Task<int> UseAsync(TokenCredential credential, DeployContext context)
    {
        if (string.IsNullOrWhiteSpace(context.ApplicationClientId))
        {
            Console.WriteLine("::notice title=Use::the test group carries no registration id yet, so test is not used this run");
            return 0;
        }

        string token;
        try
        {
            token = (await credential.GetTokenAsync(new TokenRequestContext([maas.Providers.FunctionAppRoutes.Scope(context.ApplicationClientId)]), CancellationToken.None)).Token;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"::error title=Use::no token for the test registration: {OneLine(ex.Message)}");
            return 1;
        }

        int failed = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string host = maas.Providers.FunctionAppRoutes.HostFor(context.CallHandlerName);

        foreach (var call in TestInstanceUse.Calls())
        {
            var started = watch.Elapsed;
            int status = 0;
            string body;
            try
            {
                using var request = maas.Providers.FunctionAppRoutes.InvokeRequest(maas.Providers.FunctionAppRoutes.FunctionUri(host, call.Function), call.Body.ToJsonString(), token);
                using var response = await UseHttp.SendAsync(request);
                status = (int)response.StatusCode;
                body = await response.Content.ReadAsStringAsync();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                body = OneLine(ex.Message);
            }

            var (outcome, detail) = TestInstanceUse.Judge(status, body);
            string elapsed = $"{(watch.Elapsed - started).TotalSeconds:0.0}s";

            if (outcome == TestInstanceUse.Outcome.NotGranted)
            {
                Console.WriteLine($"::notice title=Use::{call.Function} not yet granted: {detail}; the owner's device grants it with its person rows");
                return failed;
            }

            if (outcome == TestInstanceUse.Outcome.Failed)
                failed++;
            Console.WriteLine(outcome == TestInstanceUse.Outcome.Answered
                ? $"Healthy: {call.Function} on test, {detail}, {elapsed}"
                : $"::error title=Use::{call.Function} on test answered {detail}, {elapsed}");
        }

        Console.WriteLine($"Use: test answered {TestInstanceUse.Calls().Count - failed} of {TestInstanceUse.Calls().Count}, elapsed {watch.Elapsed.TotalSeconds:0}s");
        return failed;
    }

    // enrich_prompt calls a model, so it gets longer than a page's answer.
    private static readonly HttpClient UseHttp = new() { Timeout = TimeSpan.FromSeconds(120) };

    private static string OneLine(string? text) => (text ?? "nothing").ReplaceLineEndings(" ").Trim();

    private sealed class HealthLog : IDeployStepLog
    {
        public void Step(string message) => Console.WriteLine($"Data Explorer: {message}");
        public void Detail(string message) => Console.WriteLine($"Data Explorer: {message}");
        public void Success(string message) { }
        public void Error(string message) => Console.WriteLine($"Data Explorer: {message}");
    }

    private sealed class SilentLog : IDeployStepLog
    {
        public void Step(string message) { }
        public void Detail(string message) { }
        public void Success(string message) { }
        public void Error(string message) => Console.WriteLine($"Data Explorer: {message}");
    }
}
