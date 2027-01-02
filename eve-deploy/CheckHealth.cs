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
        // A page whose script or style is missing or another build's still answers 200, so each file it names is read and compared with the hash it names.
        foreach (string problem in await WebInterface.FileProblemsAsync(WebInterface.Url(context), url => Http.GetStringAsync(url), TimeSpan.FromSeconds(10)))
        {
            failed++;
            Console.WriteLine($"::error title=Health::{problem}");
        }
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

        // Asked before anything else, since a worker that has yet to write a line is the one whose log may be missing; its line is waited for beside the rest.
        // decision-a-job-that-leaves-no-line-counts-as-an-error
        var asked = DateTimeOffset.UtcNow;
        int triageFailed = await RunThroughFactoryAsync(credential, context, DeployDataFactoryErrorsPipeline.PipelineName(context), "was asked for its errors", TestInstanceUse.JudgeTriage);
        failed += triageFailed;
        var line = triageFailed == 0 ? ReadLineBackAsync(credential, context, maas.Data.ErrorTriage.FunctionName, asked) : Task.FromResult(0);

        // The test copy also learns, once it has been told something, beside its other questions since a run takes up to a minute or two; prod's own clock
        // does it there; while that is paused, only a change to what learns does. decision-a-test-deploy-makes-the-test-copy-learn
        bool test = Environment.GetEnvironmentVariable("EVE_DEPLOY_INSTANCE")?.Trim().StartsWith("test", StringComparison.OrdinalIgnoreCase) == true;
        var learning = Task.FromResult(0);
        var judging = Task.FromResult(0);
        var parted = Task.FromResult(0);
        var spoken = Task.FromResult(0);
        var joking = Task.FromResult(0);
        var settled = Task.FromResult(0);
        var said = DateTimeOffset.UtcNow;
        string? token = null;
        string ship = TestInstanceUse.Ship(said);
        int sayFailed = 0;
        int? forgot = null;
        int notReached = 0;
        string learned = string.Empty;
        if (test)
        {
            (sayFailed, token) = await SayAsync(credential, context, ship);
            failed += sayFailed;
            if (token is not null)
            {
                async Task AskForItAsync(int attempt)
                {
                    await WaitForBronzeAsync(credential, context, token, ship, said, sayAgain: attempt > 1);
                    // The turn with something worth keeping in it lands first, and settles, so the learning run reads it.
                    await joking;
                    await Task.Delay(SettleWait);
                    // Asked before it learns, while the fact stands in Bronze alone. decision-a-try-asks-for-the-fact-it-told
                    if (forgot is not null)
                        return;
                    var written = await ReadWrittenAsync(credential, context, ship, said);
                    forgot = await AskBackAsync(context, TestInstanceUse.Remember(ship, TestInstanceUse.Newcomer(ship)), (status, body) => TestInstanceUse.JudgeRemembered(status, body, ship, written), token);
                    if (forgot > 0)
                        Console.WriteLine($"::error title=Use::somebody new, asked for the {ship}: {await ReadPicksAsync(credential, context, ship, TestInstanceUse.Newcomer(ship))}");
                    notReached = await AskBackAsync(context, TestInstanceUse.TryRecall(ship, TestInstanceUse.Newcomer(ship)), (status, body) => TestInstanceUse.JudgeTryRecall(status, body, ship), token);
                    // Told and never failed on: what recall does for somebody who has heard nearly the same thing many times.
                    await CallAsync(context, TestInstanceUse.Remember(ship, TestInstanceUse.UserId), token);
                    Console.WriteLine($"::notice title=Use::somebody told of a lamp on every try, asked for the {ship}: {await ReadPicksAsync(credential, context, ship, TestInstanceUse.UserId)}");
                }

                joking = ReadJokeBackAsync(credential, context, token);
                learning = TestInstanceUse.Learns(Environment.GetEnvironmentVariable("EVE_DEPLOY_FILES"), maas.Data.NightlyRuns.MedallionPaused is not null)
                    ? RunThroughFactoryAsync(credential, context, DeployDataFactoryMedallionPipeline.PipelineName(context), "was made to learn", (status, message, activities) =>
                    {
                        var verdict = TestInstanceUse.JudgeLearning(status, message, activities);
                        learned = verdict.Detail;
                        return verdict;
                    }, AskForItAsync)
                    : AskWithoutLearningAsync(context, AskForItAsync);
                judging = JudgeSayingsAsync(context, token);
                parted = AskInPartsAsync(credential, context, token, ship, TestInstanceUse.OtherShip(said), said);
                failed += await PressAsync(context, token);
                // Beside the rest, since it waits for a row to land and a call is read back by the minute it was said in.
                settled = SettleAsync(context, token);
                failed += await DeveloperAsync(context, token);
                failed += await EraseAsync(context, token);
                failed += await TryPromptsAsync(context, token);
                failed += await AskOfPretendRowsAsync(credential, context, "Graph Tiers", "to draw a graph", async read =>
                    TestInstanceUse.JudgeTiers(await read(TestInstanceUse.TieredNodesQuery), await read(TestInstanceUse.TieredEdgesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Gold Nodes", "to draw a Gold node and find what is new", async read =>
                    TestInstanceUse.JudgeGoldNodes(await read(TestInstanceUse.GoldTieredNodesQuery), await read(TestInstanceUse.GoldTieredEdgesQuery), await read(TestInstanceUse.PretendDueNodesQuery), await read(TestInstanceUse.PretendNearNodesQuery), await read(TestInstanceUse.PretendSplitNodesQuery),
                        await read(TestInstanceUse.PretendOlderNodesQuery), await read(TestInstanceUse.PretendFamiliesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Node Types", "which types a node can be", async read =>
                    TestInstanceUse.JudgeNodeTypes(await read(TestInstanceUse.PretendNodeTypesQuery), await read(maas.Data.NodeTypeTable.Query)));
                failed += await AskOfPretendRowsAsync(credential, context, "Node Badges", "what each node is", async read =>
                    TestInstanceUse.JudgeBadges(await read(TestInstanceUse.PretendBadgesQuery), await read(TestInstanceUse.PretendNodeTypesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Matched Nodes", "which nodes a prompt's words match", async read =>
                    TestInstanceUse.JudgeMatchedNodes(await read(TestInstanceUse.MatchedNodesQuery), await read(TestInstanceUse.GoldMatchedNodesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Offered Nodes", "which nodes are nearest a whole prompt", async read =>
                    TestInstanceUse.JudgeOffered(await read(TestInstanceUse.PretendOfferedQuery)));
                failed += await AskBackAsync(context, TestInstanceUse.TryThings(ship, TestInstanceUse.Newcomer(ship)), (status, body) => TestInstanceUse.JudgeTryThings(status, body, ship), token);
                failed += await AskBackAsync(context, TestInstanceUse.TryTurnByNames(ship, TestInstanceUse.Newcomer(ship)), (status, body) => TestInstanceUse.JudgeTurnByNames(status, body, ship), token);
                failed += await AskOfPretendRowsAsync(credential, context, "Turned Down", "what silver turned down", async read =>
                    TestInstanceUse.JudgeTurnedDown(await Task.WhenAll(TestInstanceUse.PretendTurnedDownQueries.Select(async each => TestInstanceUse.TurnedDownLine(each.On, await Task.WhenAll(each.Queries.Select(read))))), await read(TestInstanceUse.TurnedDownHereQuery), await read(TestInstanceUse.PretendButterfliesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Prompted Nodes", "what the Bronze Node prompt named", async read =>
                    TestInstanceUse.JudgePretendNamed(await Task.WhenAll(TestInstanceUse.PretendNamedQueries.Select(read))));
                failed += await AskOfPretendRowsAsync(credential, context, "Gold Edges", "which lines are due and which are drawn", async read =>
                    TestInstanceUse.JudgePretendLines(await read(TestInstanceUse.PretendDueEdgesQuery), await read(TestInstanceUse.PretendDrawnEdgesQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Thumbs Down", "what goes with a memory turned down by hand", async read =>
                    TestInstanceUse.JudgePretendThumbs(await Task.WhenAll(TestInstanceUse.PretendThumbs.Select(each => TestInstanceUse.PretendThumbTakesAsync(each.Memory, read)))));
                failed += await AskOfPretendRowsAsync(credential, context, "Erased Texts", "which texts an erase for one person takes", async read =>
                    TestInstanceUse.JudgePretendUnheld(await read(TestInstanceUse.PretendUnheldQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Queue", "when each item last changed", async read =>
                    TestInstanceUse.JudgePretendQueue(await read(TestInstanceUse.PretendQueueQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Search", "to find a transcript", async read =>
                    TestInstanceUse.JudgePretendSearch(await read(TestInstanceUse.PretendSearchQuery)));
                failed += await AskOfPretendRowsAsync(credential, context, "Unread Turns", "which turns have no Silver yet", async read =>
                    TestInstanceUse.JudgePretendUnread(await read(TestInstanceUse.PretendUnreadQuery)));
                spoken = ReadCallBackAsync(credential, context, token);
                if (context.DefaultDomain is not null && !context.AddUserTried)
                {
                    var (status, body) = await CallAsync(context, TestInstanceUse.AddPretendPerson(), token);
                    string added = TestInstanceUse.PretendPersonLine(status, body);
                    Console.WriteLine($"::notice title=Pretend Person::{added}");
                    await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(maas.Data.LogLevels.Info, added)]);
                }
            }
        }

        failed += await RunThroughFactoryAsync(credential, context, DeployDataFactoryAskPipeline.PipelineName(context), "was asked a question", TestInstanceUse.JudgeRun);
        failed += await learning;
        if (token is not null)
        {
            // Read back last, when the turn has surely landed.
            int unread = await AskBackAsync(context, TestInstanceUse.ReadBack(), (status, body) => TestInstanceUse.JudgeReadBack(status, body, said), token);
            failed += await AskBackAsync(context, TestInstanceUse.LookUp(), TestInstanceUse.JudgeLookUp, token);
            int unasked = forgot ?? 1;
            if (forgot is null)
                Console.WriteLine($"::error title=Use::{context.PermanentPrefix} could not be asked for what it was told");
            failed += unasked + unread + notReached;
            Console.WriteLine($"Use: test answered {3 - sayFailed - unasked - unread} of 3");
        }
        // A copy has nobody's real prompts to read.
        if (!test)
            failed += await ReadLivePromptsAsync(credential, context);
        failed += await judging;
        failed += await parted;
        failed += await spoken;
        failed += await joking;
        failed += await settled;
        if (token is not null)
            failed += await AskBackAsync(context, TestInstanceUse.QuestionsAsked(), TestInstanceUse.JudgeQuestionsAsked, token);
        if (token is not null)
            failed += await AskBackAsync(context, TestInstanceUse.AverageTurns(), TestInstanceUse.JudgeAverages, token);
        if (TestInstanceUse.SilverWritten(learned) > 0)
            failed += await ReadSilverBackAsync(credential, context, said);
        // After the learning run, so its newest Silver is among what is looked back from.
        if (token is not null && TestInstanceUse.Marries(Environment.GetEnvironmentVariable("EVE_DEPLOY_FILES")))
            failed += await MarryAsync(credential, context, token, test);
        // Last, since a turn followed is not left for the learning run above.
        bool clocked = test && TestInstanceUse.Marries(Environment.GetEnvironmentVariable("EVE_DEPLOY_FILES"));
        if (token is not null && (clocked || TestInstanceUse.Follows(Environment.GetEnvironmentVariable("EVE_DEPLOY_FILES"))))
        {
            failed += await FollowATurnAsync(credential, context, token, clocked);
            // After it, since its line in Logs is what Silver's times are read from.
            failed += await AskBackAsync(context, TestInstanceUse.DrawTimes(), TestInstanceUse.JudgeTimes, token);
            failed += await AverageTodayAsync(credential, context);
        }
        // Words from the code would chunk a turn as well, so only its line says the Prompts table was read.
        if (token is not null)
            failed += await ReadLineBackAsync(credential, context, "embed_turn", said, maas.Data.PromptTable.ChunkedByVersion);
        failed += await line;

        // Kept in Logs for the page's In Flight, which has no other sight of the test copy: decision-the-test-copys-last-try-is-a-line-in-logs
        if (test && TestInstanceUse.TryLine(context.PermanentPrefix, Environment.GetEnvironmentVariable("EVE_DEPLOY_ROWS"), up, failed,
                Environment.GetEnvironmentVariable("EVE_DEPLOY_CHANGE")) is { } tryLine)
        {
            Console.WriteLine(tryLine);
            await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(maas.Data.LogLevels.Info, tryLine)]);
        }

        Console.WriteLine(failed == 0 ? $"Health: {context.PermanentPrefix} answers" : $"Health: {failed} not answering");
        return failed == 0 ? 0 : 1;
    }

    // The fact is still asked for while learning is paused; one that could not be asked is told as unasked by the caller.
    private static async Task<int> AskWithoutLearningAsync(DeployContext context, Func<int, Task> ask)
    {
        Console.WriteLine($"Learning: {context.PermanentPrefix} was not made to learn, {maas.Data.NightlyRuns.MedallionPaused}");
        try
        {
            await ask(1);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"Learning: {OneLine(ex.Message)}");
        }
        return 0;
    }

    // Every instance is asked one question by its own factory, prod above all, since the deploy identity may not call prod.
    // decision-the-factory-asks-the-live-eve-after-each-deploy
    private static async Task<int> RunThroughFactoryAsync(TokenCredential credential, DeployContext context, string pipelineName, string what,
        Func<string?, string, IReadOnlyList<maas.Data.DataFactoryActivityRun>, (TestInstanceUse.Outcome Outcome, string Detail)> judge, Func<int, Task>? prepare = null)
    {
        const int tries = 2;
        for (int attempt = 1; ; attempt++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (outcome, detail) = (TestInstanceUse.Outcome.Failed, string.Empty);
            try
            {
                if (prepare is not null)
                    await prepare(attempt);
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

    // A line reaches Logs by the Event Hub, seconds after it is written on most days.
    private static readonly TimeSpan LineWait = TimeSpan.FromMinutes(5);

    // An empty Logs page is good news only while eve can write to it, so the line of a call just answered is read back.
    private static async Task<int> ReadLineBackAsync(TokenCredential credential, DeployContext context, string function, DateTimeOffset since, string? holding = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string answer = string.Empty;
        try
        {
            var database = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) ?? throw new InvalidOperationException("no Data Explorer database");
            var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
            while (watch.Elapsed < LineWait)
            {
                answer = await client.QueryAsync(TestInstanceUse.LineQuery(function, since, holding), CancellationToken.None);
                if (OneNumber(answer) is > 0)
                {
                    Console.WriteLine($"Healthy: {function}'s own line reached {context.PermanentPrefix}'s Logs, {watch.Elapsed.TotalSeconds:0}s");
                    return 0;
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            answer = ex.Message;
        }
        Console.WriteLine($"::error title=Health::{function} answered and its line never reached {context.PermanentPrefix}'s Logs in {watch.Elapsed.TotalSeconds:0}s, so a failure there would not be seen; Data Explorer counted {OneNumber(answer)?.ToString() ?? "nothing readable: " + OneLine(answer)}");
        return 1;
    }

    // The prompts people sent while this went live and before it. decision-a-deploy-reads-whether-real-prompts-kept-their-memory
    private static async Task<int> ReadLivePromptsAsync(TokenCredential credential, DeployContext context)
    {
        var since = DateTimeOffset.UtcNow - LivePrompts.Window;
        try
        {
            since = LivePrompts.Since(await ReadMainDeploysAsync(), long.TryParse(Environment.GetEnvironmentVariable("GITHUB_RUN_ID"), out long run) ? run : 0, DateTimeOffset.UtcNow);
            var database = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) ?? throw new InvalidOperationException("no Data Explorer database");
            var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
            var (passed, warned, detail) = LivePrompts.Judge(maas.Data.KustoTable.Read(await client.QueryAsync(LivePrompts.Query(since), CancellationToken.None)), since);
            Console.WriteLine($"{(!passed ? "::error title=Memory::" : warned ? "::warning title=Memory::" : "Healthy: ")}{context.PermanentPrefix}, {detail}");
            return passed ? 0 : 1;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"::error title=Memory::whether {context.PermanentPrefix}'s own prompts kept their memory could not be read: {OneLine(ex.Message)}");
            return 1;
        }
    }

    // Main's last deploys, this one among them; none where GitHub does not give them, so a fault is then looked for the whole half hour back.
    private static async Task<IReadOnlyList<LivePrompts.MainDeploy>> ReadMainDeploysAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") is not { Length: > 0 } repository || Environment.GetEnvironmentVariable("GH_TOKEN") is not { Length: > 0 } token)
            return [];
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/actions/workflows/{DeployDataFactoryDeployPipeline.WorkflowFile}/runs?branch=main&per_page=20");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            request.Headers.UserAgent.ParseAdd("eve-deploy");
            using var response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return LivePrompts.ReadDeploys(await response.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.WriteLine($"::notice title=Memory::main's last deploys could not be read: {OneLine(ex.Message)}");
            return [];
        }
    }

    // refine_chunks answers within App Service's 230 seconds, and the factory takes a little on either side of it.
    private static readonly TimeSpan FactoryRunWindow = TimeSpan.FromMinutes(5);

    // A turn's chunks are made after send_event answers and reach the table through the Event Hub, so a run started at once reads nothing.
    private static readonly TimeSpan BronzeWait = TimeSpan.FromMinutes(3);

    // What recall kept of a question just asked, which reaches its table through the Event Hub some seconds later.
    private static async Task<string> ReadPicksAsync(TokenCredential credential, DeployContext context, string ship, string person)
    {
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is not { } database)
                return TestInstanceUse.Picks(null);
            var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
            string? kept = null;
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); kept is null && watch.Elapsed < PicksWait;)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                kept = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.KeptQuery(ship, person), CancellationToken.None)).Select(row => row.Text("PackedPrompt")).FirstOrDefault();
            }
            return TestInstanceUse.Picks(kept);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"what recall kept of it could not be read: {OneLine(ex.Message)}";
        }
    }

    private static readonly TimeSpan PicksWait = TimeSpan.FromSeconds(60);

    private static async Task<IReadOnlyList<string>> WrittenAsync(DataExplorerClient client, string person, DateTimeOffset said)
        => [.. maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.WrittenQuery(person, said), CancellationToken.None)).Select(row => row.Text("Chunk") ?? string.Empty)];

    // Read just before the question is asked, so a chunk that came late is not called lost; null when it can't be read.
    private static async Task<IReadOnlyList<string>?> ReadWrittenAsync(TokenCredential credential, DeployContext context, string ship, DateTimeOffset said)
    {
        try
        {
            return await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database
                ? await WrittenAsync(new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog()), TestInstanceUse.Newcomer(ship), said)
                : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"What was written down of the {ship} could not be read: {OneLine(ex.Message)}");
            return null;
        }
    }

    // Waits until one chunk holds the whole fact, which is told once more where none does.
    private static async Task WaitForBronzeAsync(TokenCredential credential, DeployContext context, string token, string ship, DateTimeOffset said, bool sayAgain)
    {
        if (sayAgain)
            await CallAsync(context, TestInstanceUse.Say(ship), token);
        if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is not { } database)
            return;

        var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool toldAgain = false;
        string answer = string.Empty;
        bool landed = await TestInstanceUse.WaitForFactAsync(
            async () =>
            {
                answer = await client.QueryAsync(maas.Data.SilverMaking.UnreadCountQuery(TestInstanceUse.UserId), CancellationToken.None);
                return OneNumber(answer) is > 0 && (await WrittenAsync(client, TestInstanceUse.Newcomer(ship), said)).Any(line => TestInstanceUse.HoldsFact(line, ship));
            },
            async () =>
            {
                toldAgain = true;
                await CallAsync(context, TestInstanceUse.Tell(ship), token);
            },
            () => watch.Elapsed,
            () => Task.Delay(TimeSpan.FromSeconds(5)));
        Console.WriteLine($"Learning: {OneNumber(answer)?.ToString() ?? "an unreadable count of"} turns to read after {watch.Elapsed.TotalSeconds:0}s");
        if (!toldAgain)
            return;

        string line = TestInstanceUse.ToldAgainLine(context.PermanentPrefix, ship, landed, await WrittenAsync(client, TestInstanceUse.Newcomer(ship), said));
        Console.WriteLine(line);
        await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(maas.Data.LogLevels.Info, line)]);
    }

    // Somebody told of two ships asks for both in one message. A fact a model wrote down without its ship is said and not failed on, since the one-ship question already judges that.
    private static async Task<int> AskInPartsAsync(TokenCredential credential, DeployContext context, string token, string first, string second, DateTimeOffset said)
    {
        string person = TestInstanceUse.ToldOfBoth(first, second);
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is not { } database)
                throw new InvalidOperationException("no Data Explorer database");
            var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
            async Task<bool> ToldAsync(string ship)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Task TellAsync() => CallAsync(context, TestInstanceUse.Tell(ship, person), token);
                await TellAsync();
                return await TestInstanceUse.WaitForFactAsync(
                    // The ship's name alone, since this question judges only that each ship is reached.
                    async () => (await WrittenAsync(client, person, said)).Any(line => TestInstanceUse.NamesShip(line, ship)),
                    TellAsync, () => watch.Elapsed, () => Task.Delay(TimeSpan.FromSeconds(5)));
            }
            var told = await Task.WhenAll(ToldAsync(first), ToldAsync(second));
            if (told.Contains(false))
            {
                Console.WriteLine($"::warning title=Use::{context.PermanentPrefix} was not asked two questions in one message, since no chunk holds the {(told[0] ? second : first)}");
                return 0;
            }
            await Task.Delay(SettleWait);
            return await AskBackAsync(context, TestInstanceUse.TryRecallInParts(first, second), (status, body) => TestInstanceUse.JudgeTryRecallInParts(status, body, first, second), token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.WriteLine($"::error title=Use::{context.PermanentPrefix} could not be asked two questions in one message: {OneLine(ex.Message)}");
            return 1;
        }
    }

    // A chat's ask waits and only the page's press starts it, on the real function app and its storage.
    private static async Task<int> PressAsync(DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var asked = await CallAsync(context, TestInstanceUse.AskFromAChat(), token);
        string? waiting = TestInstanceUse.WaitingStart((await CallAsync(context, TestInstanceUse.ListAsks(), token)).Body);
        var chatAnswered = await CallAsync(context, TestInstanceUse.AnswerAsk(waiting ?? "none", maas.Data.OwnerPress.FromChat), token);
        var pressed = await CallAsync(context, TestInstanceUse.AnswerAsk(waiting ?? "none", maas.Data.OwnerPress.FromPage), token);
        var (outcome, detail) = TestInstanceUse.JudgePress(asked, waiting, chatAnswered.Status, pressed);
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Press::")}{context.PermanentPrefix}, asked to start Hearth: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered ? 0 : 1;
    }

    // A yes said in a chat lets the very words it was to past the press, found where enrich_prompt keeps what was typed.
    private static async Task<int> SettleAsync(DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string read = (await CallAsync(context, TestInstanceUse.ReadSettled(), token)).Body, words = TestInstanceUse.SettledWords(read);
        var (passed, told) = TestInstanceUse.JudgeReviewed(await CallAsync(context, TestInstanceUse.SaveUnreviewed(words), token), await CallAsync(context, TestInstanceUse.SaveReviewed(words, read), token));
        bool reviewed = passed == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(reviewed ? "Healthy: " : "::error title=Reviewed::")}{context.PermanentPrefix}, asked to save a prompt's new words: {told}, {watch.Elapsed.TotalSeconds:0}s");
        await CallAsync(context, TestInstanceUse.SaySettled(words), token);
        var (outcome, detail) = TestInstanceUse.JudgeSettled(await CallAsync(context, TestInstanceUse.SaveSettled(words), token));
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Settled::")}{context.PermanentPrefix}, asked to save a settled wording: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered && reviewed ? 0 : 1;
    }

    // What a developer's own sign-in reaches, asked of the real function app before any such account exists.
    private static async Task<int> DeveloperAsync(DeployContext context, string token)
    {
        var queue = await CallAsync(context, TestInstanceUse.ReadAsADeveloper(maas.Data.QueueTable.GetFunctionName), token);
        var talks = await CallAsync(context, TestInstanceUse.ReadAsADeveloper(maas.Data.OperationalAnswer.GetTranscriptsFunctionName), token);
        var (outcome, detail) = TestInstanceUse.JudgeDeveloper(queue, talks.Status);
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Developer::")}{context.PermanentPrefix}, asked as a developer: {detail}");
        return answered ? 0 : 1;
    }

    // The Prompts page's try, asked a step at a time as the page asks, since a fake model can't show that a real one's replies are handed back whole.
    private static async Task<int> TryPromptsAsync(DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (saidAt, replies) = (DateTimeOffset.UtcNow, "[]");
        var (outcome, detail) = (TestInstanceUse.Outcome.Failed, "it never ended");
        for (int step = 0; step < TestInstanceUse.MostTrySteps; step++)
        {
            var (status, body) = await CallAsync(context, TestInstanceUse.TryPrompts(saidAt, replies), token);
            (var verdict, replies) = TestInstanceUse.JudgeTryPrompts(status, body);
            if (verdict is null)
                continue;
            (outcome, detail) = verdict.Value;
            break;
        }
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Try Prompts::")}{context.PermanentPrefix}, asked to try its prompts: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered ? 0 : 1;
    }

    // A page's own queries over made-up rows, since a fake answer can't show what a query makes of them.
    private static async Task<int> AskOfPretendRowsAsync(TokenCredential credential, DeployContext context, string title, string asked,
        Func<Func<string, Task<IReadOnlyList<maas.Data.KustoRow>>>, Task<(TestInstanceUse.Outcome Outcome, string Detail)>> judge)
    {
        var (outcome, detail) = (TestInstanceUse.Outcome.Failed, "no database was found");
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database)
            {
                var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
                (outcome, detail) = await judge(async query => maas.Data.KustoTable.Read(await client.QueryAsync(query, CancellationToken.None)));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            detail = OneLine(ex.Message);
        }
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : $"::error title={title}::")}{context.PermanentPrefix}, asked {asked}: {detail}");
        return answered ? 0 : 1;
    }

    // Gold kept, then read back as recall and the next look back read it; first the look back itself over made-up rows, since the copy's own can't show what is left out.
    private static async Task<int> MarryAsync(TokenCredential credential, DeployContext context, string token, bool test)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (outcome, detail) = (TestInstanceUse.Outcome.Failed, "no database was found");
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database)
            {
                var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
                async Task<IReadOnlyList<maas.Data.KustoRow>> ReadAsync(string query) => maas.Data.KustoTable.Read(await client.QueryAsync(query, CancellationToken.None));
                (outcome, detail) = TestInstanceUse.JudgePretendGold(await ReadAsync(TestInstanceUse.PretendGoldQuery));
                var (due, dueDetail) = TestInstanceUse.JudgePretendDue(await ReadAsync(TestInstanceUse.PretendDueQuery));
                (outcome, detail) = (due == TestInstanceUse.Outcome.Answered ? outcome : due, $"{detail}; {dueDetail}");
                var ids = (await ReadAsync(TestInstanceUse.ToMarryQuery)).Select(row => row.Text("MemoryId") ?? string.Empty).ToList();
                if (ids.Count == 0)
                    detail += "; every memory of the parrot is in a Gold already";
                else if (outcome == TestInstanceUse.Outcome.Answered)
                {
                    foreach (var use in test ? TestInstanceUse.UseGoldPrompts : [])
                        if (await CallAsync(context, use, token) is var (used, said) && TestInstanceUse.NotInUse(used, said) is { } refused)
                            throw new InvalidOperationException($"a Gold prompt was not put in use: {refused}");
                    var since = DateTimeOffset.UtcNow.AddSeconds(-5);
                    var (status, body) = await CallAsync(context, TestInstanceUse.MakeGold(ids), token);
                    (outcome, string told) = TestInstanceUse.JudgeGold(status, body);
                    detail += $"; {told}";
                    if (outcome == TestInstanceUse.Outcome.Answered)
                    {
                        (outcome, string kept) = (TestInstanceUse.Outcome.Failed, "what was kept did not land");
                        for (var asked = watch.Elapsed; watch.Elapsed - asked < BronzeWait;)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(5));
                            if (TestInstanceUse.JudgeGoldKept(body, await ReadAsync(TestInstanceUse.GoldKeptQuery(since))) is not { } verdict)
                                continue;
                            (outcome, kept) = verdict;
                            break;
                        }
                        detail += $"; {kept}";
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            (outcome, detail) = (TestInstanceUse.Outcome.Failed, OneLine(ex.Message));
        }
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Gold::")}{context.PermanentPrefix}, asked to marry memories: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered ? 0 : 1;
    }

    // The locks on erasing, asked of the real route, since a test of the lock cannot see whether the route uses it.
    private static async Task<int> EraseAsync(DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var everyones = await CallAsync(context, TestInstanceUse.EraseEveryones(), token);
        var notAnAdmin = await CallAsync(context, TestInstanceUse.EraseWithoutBeingAnAdmin(), token);
        var (outcome, detail) = TestInstanceUse.JudgeErase(everyones, notAnAdmin);
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Erase::")}{context.PermanentPrefix}, asked to erase what it may not: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered ? 0 : 1;
    }

    // A made-up spoken call sent as a chat sends one, then read back from Transcripts. decision-a-spoken-call-is-recorded-saying-by-saying
    private static async Task<int> ReadCallBackAsync(TokenCredential credential, DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var times = TestInstanceUse.CallTimes(DateTimeOffset.UtcNow);
        var (status, body) = await CallAsync(context, TestInstanceUse.SpokenCall(times), token);
        string said = OneLine(body);
        try
        {
            var client = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database
                ? new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog())
                : throw new InvalidOperationException("no database was found");
            while (status == 200 && watch.Elapsed < BronzeWait)
            {
                var rows = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.CallQuery(times), CancellationToken.None));
                if (TestInstanceUse.JudgeCallRead(rows, times) is { } verdict)
                {
                    var before = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.CallPaddingQuery(times), CancellationToken.None));
                    await client.QueryAsync(TestInstanceUse.KnownSilverQuery(DateTimeOffset.UtcNow), CancellationToken.None);
                    bool shown = before.Count > 0 && before[0].Text("Response") == TestInstanceUse.CallSayings[^2].Response;
                    bool ok = shown && verdict.Outcome == TestInstanceUse.Outcome.Answered;
                    string found = $"{context.PermanentPrefix}, {verdict.Detail}, {(shown ? "the saying before shown to the next" : "the saying before not shown to the next")}, {watch.Elapsed.TotalSeconds:0}s";
                    Console.WriteLine(ok ? $"Healthy: {found}" : $"::error title=Health::{found}");
                    return ok ? 0 : 1;
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            said = OneLine(ex.Message);
        }
        Console.WriteLine($"::error title=Health::a spoken call sent to {context.PermanentPrefix} did not read back in {watch.Elapsed.TotalSeconds:0}s; it answered {status}: {said}");
        return 1;
    }

    // A turn is read for Silver once its Bronze has stood this long, and a little over.
    private static readonly TimeSpan SettleWait = TimeSpan.FromSeconds(75);

    // The Silver the copy said it wrote, read back in its own words, since a send that never lands moves the mark past the turns and loses them.
    private static async Task<int> ReadSilverBackAsync(TokenCredential credential, DeployContext context, DateTimeOffset since)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string found = "no database was found";
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database)
            {
                var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
                while (watch.Elapsed < BronzeWait)
                {
                    var rows = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.SilverQuery(since), CancellationToken.None));
                    if (rows.Count > 0)
                    {
                        var (outcome, detail) = TestInstanceUse.JudgeSilver(rows);
                        bool ok = outcome == TestInstanceUse.Outcome.Answered;
                        string made = $"{context.PermanentPrefix}, {detail}, {watch.Elapsed.TotalSeconds:0}s";
                        Console.WriteLine(ok ? $"Healthy: {made}" : $"::error title=Health::{made}");
                        return ok ? 0 : 1;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                found = "none landed";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            found = OneLine(ex.Message);
        }
        Console.WriteLine($"::error title=Health::the Silver {context.PermanentPrefix} wrote did not read back in {watch.Elapsed.TotalSeconds:0}s: {found}");
        return 1;
    }

    private static async Task<int> AverageTodayAsync(TokenCredential credential, DeployContext context)
    {
        var (outcome, detail) = (TestInstanceUse.Outcome.Failed, "no database was found");
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database)
            {
                var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog());
                async Task<IReadOnlyList<maas.Data.KustoRow>> ReadAsync(string query) => maas.Data.KustoTable.Read(await client.QueryAsync(query, CancellationToken.None));
                (outcome, detail) = TestInstanceUse.JudgeAveragesOfToday(await ReadAsync(TestInstanceUse.AveragesOfTodayQuery(DateTimeOffset.UtcNow)));
                var (pretend, came) = TestInstanceUse.JudgePretendAverages(await ReadAsync(TestInstanceUse.PretendAveragesQuery(DateTimeOffset.UtcNow)));
                (outcome, detail) = (outcome == TestInstanceUse.Outcome.Answered ? pretend : outcome, $"{detail}; {came}");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            detail = OneLine(ex.Message);
        }
        bool ok = outcome == TestInstanceUse.Outcome.Answered;
        string said = $"{context.PermanentPrefix}, today among its averages: {detail}";
        Console.WriteLine(ok ? $"Healthy: {said}" : $"::error title=Health::{said}");
        return ok ? 0 : 1;
    }

    // The app reads the switch once a minute.
    private static readonly TimeSpan SwitchWait = TimeSpan.FromSeconds(70);

    private static readonly TimeSpan NameWait = TimeSpan.FromMinutes(2);

    // A turn told to the copy with Silver Follows Bronze on, and the nodes made of it by themselves read back. decision-silver-follows-bronze
    private static async Task<int> FollowATurnAsync(TokenCredential credential, DeployContext context, string token, bool clocked)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (outcome, detail) = (TestInstanceUse.Outcome.Failed, string.Empty);
        // Said at the end and not at once, so a fault in the clock's Gold is not hidden behind it.
        string? unfound = null;
        try
        {
            var client = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database
                ? new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog())
                : throw new InvalidOperationException("no database was found");
            var (status, body) = await CallAsync(context, TestInstanceUse.FollowBronze(on: true), token);
            detail = $"the switch answered {status}: {OneLine(body)}";
            if (status == 200)
            {
                (status, body) = await CallAsync(context, TestInstanceUse.NameThings(on: true), token);
                detail = $"Bronze Node's switch answered {status}: {OneLine(body)}";
            }
            await Task.Delay(SwitchWait);
            var said = DateTimeOffset.UtcNow.AddSeconds(-5);
            string keptFirst = string.Empty;
            string? name = null;
            bool joinsSaid = false;
            if (status == 200)
            {
                (status, body) = await CallAsync(context, TestInstanceUse.SayFirst(), token);
                detail = $"what was said to it was not kept before its answer; it answered {status}";
                if (status == 200)
                    keptFirst = await KeptAsync(false) ?? throw new InvalidOperationException(detail);
            }
            // Read until it lands; what went wrong is thrown, since the rest would only repeat it.
            async Task<string?> KeptAsync(bool answered)
            {
                for (var since = watch.Elapsed; watch.Elapsed - since < BronzeWait;)
                {
                    if (TestInstanceUse.JudgeKeptFirst(maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.KeptFirstQuery(said), CancellationToken.None)), answered) is { } verdict)
                        return verdict.Outcome == TestInstanceUse.Outcome.Answered ? verdict.Detail : throw new InvalidOperationException(verdict.Detail);
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                return null;
            }
            if (status == 200)
            {
                (status, body) = await CallAsync(context, TestInstanceUse.Joke(), token);
                detail = $"no Silver node of a turn told to it, or no step of the prompts that made it, landed; the turn answered {status}: {OneLine(body)}";
            }
            for (var since = watch.Elapsed; status == 200 && watch.Elapsed - since < BronzeWait;)
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                if (TestInstanceUse.JudgeFollowed(maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.FollowedLinesQuery(said), CancellationToken.None)),
                        maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.FollowedNodesQuery(said), CancellationToken.None)),
                        maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.FollowedStepsQuery(said), CancellationToken.None))) is not { } verdict)
                    continue;
                (outcome, detail) = verdict;
                break;
            }
            if (outcome == TestInstanceUse.Outcome.Answered)
            {
                string keptWhole = await KeptAsync(true) ?? throw new InvalidOperationException($"{keptFirst}; its answer never joined it");
                detail = $"{keptFirst}; {keptWhole}; {detail}";
                (outcome, string followed) = (TestInstanceUse.Outcome.Failed, detail);
                detail = $"{followed}; nothing the Bronze Node prompt named landed";
                for (var since = watch.Elapsed; watch.Elapsed - since < BronzeWait;)
                {
                    var rows = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.NamedQuery(said), CancellationToken.None));
                    if (TestInstanceUse.JudgeNamed(rows) is { } named)
                    {
                        (outcome, detail) = (named.Outcome, $"{followed}; {named.Detail}");
                        name = TestInstanceUse.NameToFind(rows);
                        break;
                    }
                    await Task.Delay(TimeSpan.FromSeconds(5));
                }
                // Read by the code itself with the switch on, and off again below. A turn it gave no name of two words proves nothing either way.
                if (outcome == TestInstanceUse.Outcome.Answered)
                {
                    (status, body) = await CallAsync(context, TestInstanceUse.ReadByPrompt(on: true), token);
                    if (TestInstanceUse.JudgePressed(status, body) is { Outcome: not TestInstanceUse.Outcome.Answered } pressed)
                        unfound = $"Bronze Nodes From The Prompt: {pressed.Detail}";
                    await CallAsync(context, TestInstanceUse.JudgeEdges(on: true), token);
                    await CallAsync(context, TestInstanceUse.JoinEdges(on: true), token);
                    await Task.Delay(SwitchWait);
                }
                if (outcome == TestInstanceUse.Outcome.Answered && name is not null && unfound is null)
                {
                    // Each running copy of the app reads the switch for itself, so one may answer before it has.
                    for (var since = watch.Elapsed; ;)
                    {
                        (status, body) = await CallAsync(context, TestInstanceUse.FindNamed(name), token);
                        var readBack = TestInstanceUse.JudgeFound(status, body, name);
                        if (readBack.Outcome == TestInstanceUse.Outcome.Answered)
                            detail = $"{detail}; {readBack.Detail}";
                        else if (watch.Elapsed - since < NameWait)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(5));
                            continue;
                        }
                        else
                            unfound = $"asked for {NameWait.TotalMinutes:0} minutes: {readBack.Detail}";
                        break;
                    }
                }
                // No join is made while the prompt's names are not read, so a name that was not found leaves nothing to ask here.
                if (outcome == TestInstanceUse.Outcome.Answered && unfound is null)
                {
                    (outcome, string before) = (TestInstanceUse.Outcome.Failed, detail);
                    var joined = DateTimeOffset.UtcNow.AddSeconds(-5);
                    (status, body) = await CallAsync(context, TestInstanceUse.SayJoins(), token);
                    detail = $"{before}; no Silver edge of a turn told to it landed; the turn answered {status}: {OneLine(body)}";
                    for (var since = watch.Elapsed; status == 200 && watch.Elapsed - since < BronzeWait;)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5));
                        if (TestInstanceUse.JudgeJoins(maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.JoinsQuery(joined), CancellationToken.None))) is not { } edges)
                            continue;
                        (outcome, detail, joinsSaid) = (edges.Outcome, $"{before}; {edges.Detail}", true);
                        break;
                    }
                }
            }
            if (clocked && outcome == TestInstanceUse.Outcome.Answered)
            {
                (outcome, string silver) = (TestInstanceUse.Outcome.Failed, detail);
                bool looked = false;
                for (var since = watch.Elapsed; watch.Elapsed - since < BronzeWait;)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10));
                    (status, body) = await CallAsync(context, TestInstanceUse.Tick(), token);
                    if (TestInstanceUse.JudgeClockedGold(status, body, maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.ClockedQuery(said), CancellationToken.None))) is not { } gold)
                        continue;
                    (looked, outcome, detail) = (true, gold.Outcome, $"{silver}; {gold.Detail}");
                    break;
                }
                // A line waits for both its things to have a Gold node, so it is made a tick or two after those are.
                if (outcome == TestInstanceUse.Outcome.Answered && joinsSaid)
                {
                    (outcome, string nodes) = (TestInstanceUse.Outcome.Failed, detail);
                    detail = $"{nodes}; no Gold edge between the two things told outright landed";
                    for (var since = watch.Elapsed; watch.Elapsed - since < BronzeWait;)
                    {
                        (status, body) = await CallAsync(context, TestInstanceUse.Tick(), token);
                        await Task.Delay(TimeSpan.FromSeconds(10));
                        if (TestInstanceUse.JudgeGoldEdges(status, body, maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.GoldEdgesQuery(said), CancellationToken.None))) is not { } edges)
                            continue;
                        (outcome, detail) = (edges.Outcome, $"{nodes}; {edges.Detail}");
                        break;
                    }
                }
                if (!looked)
                    detail = $"{silver}; {TestInstanceUse.NothingClocked(status, body, maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.NewestErrorQuery(said), CancellationToken.None)))}";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            (outcome, detail) = (TestInstanceUse.Outcome.Failed, OneLine(ex.Message));
        }
        if (unfound is not null)
            (outcome, detail) = (TestInstanceUse.Outcome.Failed, $"{unfound}; {(outcome == TestInstanceUse.Outcome.Answered ? "all else was as it should be" : "and then")}: {detail}");
        await CallAsync(context, TestInstanceUse.FollowBronze(on: false), token);
        await CallAsync(context, TestInstanceUse.NameThings(on: false), token);
        await CallAsync(context, TestInstanceUse.ReadByPrompt(on: false), token);
        await CallAsync(context, TestInstanceUse.JudgeEdges(on: false), token);
        await CallAsync(context, TestInstanceUse.JoinEdges(on: false), token);
        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine($"{(answered ? "Healthy: " : "::error title=Follow Bronze::")}{context.PermanentPrefix}, told a turn: {detail}, {watch.Elapsed.TotalSeconds:0}s");
        return answered ? 0 : 1;
    }

    // A plain fact and a joke told to the copy, and the kinds it filed them under; chunks that never land are said and not failed, since the fact told
    // above already fails a copy that writes nothing down. decision-a-joke-is-kept-and-never-remembered
    private static async Task<int> ReadJokeBackAsync(TokenCredential credential, DeployContext context, string token)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var said = DateTimeOffset.UtcNow.AddSeconds(-5);
        var (status, body) = await CallAsync(context, TestInstanceUse.Joke(), token);
        string why = $"it answered {status}: {OneLine(body)}";
        try
        {
            var client = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) is { } database
                ? new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new SilentLog())
                : throw new InvalidOperationException("no database was found");
            while (status == 200 && watch.Elapsed < BronzeWait)
            {
                var landed = maas.Data.KustoTable.Read(await client.QueryAsync(TestInstanceUse.JokeQuery(said), CancellationToken.None));
                if (TestInstanceUse.JudgeJoke(landed) is { } verdict)
                {
                    bool ok = verdict.Outcome == TestInstanceUse.Outcome.Answered;
                    string found = $"{context.PermanentPrefix}, {verdict.Detail}, {watch.Elapsed.TotalSeconds:0}s";
                    Console.WriteLine(ok ? $"Healthy: {found}" : $"::error title=Health::{found}");
                    return ok ? 0 : 1;
                }
                await Task.Delay(TimeSpan.FromSeconds(5));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            why = OneLine(ex.Message);
        }
        Console.WriteLine($"::warning title=Health::a plain fact and a joke told to {context.PermanentPrefix} did not both read back in {watch.Elapsed.TotalSeconds:0}s; {why}");
        return 0;
    }

    // A model's answer varies, so sayings judged wrongly are judged once more before the deploy fails. decision-a-try-has-the-copy-judge-chunks-with-known-answers
    private static async Task<int> JudgeSayingsAsync(DeployContext context, string token)
    {
        const int tries = 2;
        for (int attempt = 1; ; attempt++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (status, body) = await CallAsync(context, TestInstanceUse.Sayings(), token);
            var (outcome, detail) = TestInstanceUse.JudgeSayings(status, body);
            string said = $"{context.PermanentPrefix} judged memories with known answers: {detail}, {watch.Elapsed.TotalSeconds:0}s";
            if (outcome == TestInstanceUse.Outcome.Answered)
            {
                Console.WriteLine($"Healthy: {said}");
                return 0;
            }

            if (attempt == tries)
            {
                Console.WriteLine($"::error title=Health::{said}");
                return 1;
            }
            Console.WriteLine($"{said}; asking once more");
        }
    }

    private static async Task<(int Status, string Body)> CallAsync(DeployContext context, TestInstanceUse.Call call, string token)
    {
        try
        {
            string host = maas.Providers.FunctionAppRoutes.HostFor(context.CallHandlerName);
            using var request = maas.Providers.FunctionAppRoutes.InvokeRequest(maas.Providers.FunctionAppRoutes.FunctionUri(host, call.Function), call.Body.ToJsonString(), token);
            foreach (var (name, value) in call.Headers ?? new Dictionary<string, string>())
                request.Headers.TryAddWithoutValidation(name, value);
            using var response = await UseHttp.SendAsync(request);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, OneLine(ex.Message));
        }
    }

    // The one number a query of one row and one column answers, or null.
    private static long? OneNumber(string answer)
        => long.TryParse(System.Text.RegularExpressions.Regex.Match(answer, @"""Rows"":\s*\[\s*\[\s*(\d+)\s*\]\s*\]").Groups[1].Value, out long number) ? number : null;

    // Test is used and not only deployed: told one thing as a chat would tell it, as the deploy identity. The token comes back
    // only where test let the deploy identity in, since without it nothing more can be asked. decision-a-test-deploy-uses-test-not-only-deploys-it
    private static async Task<(int Failed, string? Token)> SayAsync(TokenCredential credential, DeployContext context, string ship)
    {
        if (string.IsNullOrWhiteSpace(context.ApplicationClientId))
        {
            Console.WriteLine("::notice title=Use::the test group carries no registration id yet, so test is not used this run");
            return (0, null);
        }

        string token;
        try
        {
            token = (await credential.GetTokenAsync(new TokenRequestContext([maas.Providers.FunctionAppRoutes.Scope(context.ApplicationClientId)]), CancellationToken.None)).Token;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"::error title=Use::no token for the test registration: {OneLine(ex.Message)}");
            return (1, null);
        }

        var call = TestInstanceUse.Say(ship);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (status, body) = await CallAsync(context, call, token);
        var (outcome, detail) = TestInstanceUse.Judge(status, body);
        if (outcome == TestInstanceUse.Outcome.NotGranted)
        {
            Console.WriteLine($"::notice title=Use::{call.Function} not yet granted: {detail}; the owner's device grants it with its person rows");
            return (0, null);
        }

        bool answered = outcome == TestInstanceUse.Outcome.Answered;
        Console.WriteLine(answered
            ? $"Healthy: {call.Function} on test, {detail}, {watch.Elapsed.TotalSeconds:0.0}s"
            : $"::error title=Use::{call.Function} on test answered {detail}, {watch.Elapsed.TotalSeconds:0.0}s");
        // Told alone, so the ship's fact is all this person has heard; one that does not land is told once more, and then said not to have.
        await CallAsync(context, TestInstanceUse.Tell(ship), token);
        return (answered ? 0 : 1, token);
    }

    // Asked twice before it fails, since a cluster still waking answers the second.
    private static async Task<int> AskBackAsync(DeployContext context, TestInstanceUse.Call call, Func<int, string, (TestInstanceUse.Outcome Outcome, string Detail)> judge, string token)
    {
        const int tries = 2;
        for (int attempt = 1; ; attempt++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (status, body) = await CallAsync(context, call, token);
            var (outcome, detail) = judge(status, body);
            string found = $"{call.Function} on test, {detail}, {watch.Elapsed.TotalSeconds:0.0}s";
            if (outcome == TestInstanceUse.Outcome.Answered)
            {
                Console.WriteLine($"Healthy: {found}");
                return 0;
            }

            if (attempt == tries)
            {
                Console.WriteLine($"::error title=Use::{found}");
                return 1;
            }
            Console.WriteLine($"{found}; asking once more");
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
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
