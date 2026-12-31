using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// Whether Data Factory's one clock still ticks, asked from GitHub, since everything in eve that would notice is started by that clock. One standing still has the
// errors job started here, which puts it on the queue; Data Explorer is woken first, since that too was the clock's work.
// decision-a-stopped-clock-is-told-from-outside-it
public static class CheckClock
{
    public static async Task RunAsync(TokenCredential credential, DeployContext context)
    {
        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(1), CancellationToken.None);
            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            var now = DateTimeOffset.UtcNow;
            var (runs, error) = await QuietJobs.ReadRunsAsync(body => AskAsync(http, factoryId, body), context.PermanentPrefix, now);
            if (error is not null)
                throw new InvalidOperationException(error);
            // This asks about the live eve alone, which always runs a schedule, so no tick at all is never good news.
            if (!QuietJobs.HasTicked(runs))
            {
                Console.WriteLine($"::warning title=Clock::No tick of {context.PermanentPrefix}'s clock was found in the days read, so whether it ticks is not known");
                return;
            }
            if (!QuietJobs.ClockStands(runs, now))
            {
                Console.WriteLine($"Clock: {context.PermanentPrefix}'s ticks");
                return;
            }

            await DeployAll.ResumeAsync(credential, context, new ConsoleLog());
            var (_, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(
                http, factoryId, DeployDataFactoryErrorsPipeline.PipelineName(context), [], CancellationToken.None, window: TimeSpan.FromMinutes(5));
            Console.WriteLine($"::error title=Clock::{context.PermanentPrefix}'s clock has not ticked in {QuietJobs.MostBetweenTicks.TotalMinutes:0} minutes; the errors job was started and ended {status ?? "not yet"} {DeployArm.Trim(message ?? "")}".TrimEnd());
        }
        // Never fails the list it runs beside; the next build or deploy looks again.
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            Console.WriteLine($"::warning title=Clock::Whether the clock ticks could not be read: {FailureChain.Describe(failure).ReplaceLineEndings(" ")}");
        }
    }

    private static async Task<(JsonNode? Answer, string? Error)> AskAsync(HttpClient http, string factoryId, JsonObject body)
    {
        using var response = await http.PostAsync(NightlyRuns.QueryRunsUri(factoryId, DeployDataFactoryPipelines.ApiVersion),
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
        string text = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? (JsonNode.Parse(text), null) : (null, $"{(int)response.StatusCode} {DeployArm.Trim(text)}");
    }

    private sealed class ConsoleLog : IDeployStepLog
    {
        public void Step(string message) => Console.WriteLine(message);
        public void Detail(string message) => Console.WriteLine(message);
        public void Success(string message) => Console.WriteLine(message);
        public void Error(string message) => Console.WriteLine(message);
    }
}
