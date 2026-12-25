using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;
using System.Threading;
using System;
using Azure.Core.Pipeline;
using Azure.Core;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager;
using Azure;
using Xunit;
using maas.Data;
using maas.Diagnostics;
using maas.Providers;
using maas.Deploy;
using maas;

namespace maas.Tests;

// Exercises probe retries, deployment startup decisions and failure reporting.
public class ConnectionAndProbeGuardTests
{

    // One lost TLS handshake must not fail a probe; every probe funnels through GuardAsync, so the retry belongs there.
    [Fact]
    public async Task AProbeDoesNotAnswerOnTheFirstTransientNetworkError()
    {
        int attempts = 0;

        var presence = await DeployProbe.GuardAsync(() =>
        {
            attempts++;

            if (attempts == 1)
                throw new HttpRequestException(
                    "The SSL connection could not be established, see inner exception.",
                    new AuthenticationException("Authentication failed because the remote party has closed the transport stream."));

            return Task.FromResult(DeployStepPresence.Exists("everelay"));
        }, TimeSpan.Zero);

        Assert.Equal(2, attempts);
        Assert.Equal(DeployStepPresenceState.Exists, presence.State);
    }

    // .. and the retry must not be infinite, nor swallow a real answer.
    [Fact]
    public async Task APersistentTransportFailureIsStillReported()
    {
        int attempts = 0;

        var presence = await DeployProbe.GuardAsync(() =>
        {
            attempts++;
            throw new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new SocketException(10054));
        }, TimeSpan.Zero);

        Assert.True(attempts > 1, "A transport failure was reported without being retried at all.");
        Assert.True(attempts <= 5, $"A transport failure was retried {attempts} times; the probe runs on tab load.");
        Assert.NotEqual(DeployStepPresenceState.Exists, presence.State);
    }

    // A refusal is an answer and must not be retried into a slow one.
    [Fact]
    public async Task ARefusalIsNotRetried()
    {
        int attempts = 0;

        await DeployProbe.GuardAsync(() =>
        {
            attempts++;
            throw new InvalidOperationException("The client does not have authorization to perform action.");
        });

        Assert.Equal(1, attempts);
    }

    // An HttpClient timeout is a cancellation with a TimeoutException inside; it must be retried like any slow transport, not thrown past the guard as if the caller stopped.
    [Fact]
    public async Task AProbeTimeoutIsRetriedAsATransportFailure()
    {
        int attempts = 0;

        var presence = await DeployProbe.GuardAsync(() =>
        {
            attempts++;

            if (attempts == 1)
                throw new TaskCanceledException(
                    "The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.",
                    new TimeoutException("The operation was canceled."));

            return Task.FromResult(DeployStepPresence.Exists("evekv"));
        }, TimeSpan.Zero);

        Assert.Equal(2, attempts);
        Assert.Equal(DeployStepPresenceState.Exists, presence.State);
    }

    // A cancellation with no timeout inside is the caller stopping, and the guard must let it go.
    [Fact]
    public async Task AProbeCancelledByItsCallerIsNotRetried()
    {
        int attempts = 0;

        await Assert.ThrowsAsync<OperationCanceledException>(() => DeployProbe.GuardAsync(() =>
        {
            attempts++;
            throw new OperationCanceledException();
        }, TimeSpan.Zero));

        Assert.Equal(1, attempts);
    }

    // A Deploy All row whose ARM call waited out its timeout runs once more, so one slow answer does not fail a whole run.
    [Theory]
    [InlineData(true, 2, "timeout")] // An HttpClient timeout, the burst that failed four person rows at once
    [InlineData(false, 1, "refusal")] // A refusal is an answer and is not asked again
    [InlineData(true, 2, "lost request")] // A request lost in transit, as the MCP server row's at 10:47Z, which its own catch once swallowed
    public async Task ADeployRowIsRunOnceMoreOnlyAfterATransportFailure(bool transport, int expectedAttempts, string equivalenceClass)
    {
        int attempts = 0;
        int retries = 0;
        Exception first = equivalenceClass switch
        {
            "timeout" => new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.", new TimeoutException()),
            "lost request" => new HttpRequestException("An error occurred while sending the request.", new IOException("Unable to read data from the transport connection.")),
            _ => new InvalidOperationException("The client does not have authorization to perform action.")
        };

        try
        {
            await RetryDeployStep.RunAsync(() =>
            {
                attempts++;
                return attempts == 1 ? Task.FromException<bool>(first) : Task.FromResult(true);
            }, _ => retries++);
        }
        catch (InvalidOperationException) when (!transport)
        {
        }

        Assert.True(expectedAttempts == attempts, equivalenceClass);
        Assert.Equal(expectedAttempts - 1, retries);
    }

    // Data Explorer is stopped every night, sometimes under a deploy, and a second try at once fails as the first did; it must start the cluster once and wait.
    [Theory]
    [InlineData("host not found", "Stopped,Starting,Running", 2, 1)] // The row's read throws, the host's name being withdrawn
    [InlineData("failed result", "Stopping,Stopped,Starting,Running", 2, 1)] // A row that reports the stop as its own failure, as an ARM deployment does
    [InlineData("failed result", "", 1, 0)] // No cluster to wait for, so the failure is the row's own answer
    public async Task ARowCaughtByTheNightlyStopWaitsForDataExplorerAndRunsOnceMore(string firstTry, string states, int expectedAttempts, int expectedStarts)
    {
        var left = new Queue<string>(states.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var log = new CapturingLog();
        int attempts = 0, starts = 0;
        bool running = false;

        bool succeeded = await RetryDeployStep.RunAsync(
            () =>
            {
                attempts++;
                return running || firstTry == "failed result"
                    ? Task.FromResult(running)
                    : Task.FromException<bool>(new HttpRequestException("Name or service not known (evedec.westus3.kusto.windows.net:443)", new SocketException((int)SocketError.HostNotFound)));
            },
            _ => { },
            result => !result,
            async () => running = await DeployAzureDataExplorer.WaitUntilRunningAsync(
                "evedec",
                () => Task.FromResult(left.TryDequeue(out var state) ? state : null),
                () => { starts++; return Task.CompletedTask; },
                log,
                _ => Task.CompletedTask));

        Assert.Equal(expectedAttempts, attempts);
        Assert.Equal(expectedStarts, starts);
        Assert.Equal(expectedAttempts == 2, succeeded);
    }

    // A cluster that never comes back must fail the deploy in the end rather than hold the line behind it for good.
    [Fact]
    public async Task AClusterThatNeverStartsIsGivenUpOn()
    {
        var waited = TimeSpan.Zero;

        await Assert.ThrowsAsync<TimeoutException>(() => DeployAzureDataExplorer.WaitUntilRunningAsync(
            "evedec", () => Task.FromResult<string?>("Starting"), () => Task.CompletedTask, new CapturingLog(), wait => { waited += wait; return Task.CompletedTask; }));

        Assert.Equal(TimeSpan.FromMinutes(40), waited);
    }

    // Rows run side by side, so one stop fails several at once: they share one wait, and one that asks just after it ended is not told nothing had stopped.
    [Fact]
    public async Task RowsCaughtByOneStopShareOneWait()
    {
        var cluster = new TaskCompletionSource<bool>();
        int waits = 0;
        var resume = new maas.DeployFromGitHub.ResumeDataExplorer(() => { waits++; return waits == 1 ? cluster.Task : Task.FromResult(false); });
        var before = DateTimeOffset.UtcNow;

        var first = resume.RanIntoStopAsync(before);
        var second = resume.RanIntoStopAsync(before);
        cluster.SetResult(true);

        Assert.True(await first);
        Assert.True(await second);
        Assert.True(await resume.RanIntoStopAsync(before));
        Assert.Equal(1, waits);
        Assert.False(await resume.RanIntoStopAsync(DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Equal(2, waits);
    }

    // A row that catches its own errors still lets a lost connection reach RetryDeployStep, and says the whole chain when it fails.
    [Fact]
    public async Task ARowThatCatchesItsOwnErrorsIsRunOnceMoreAfterALostConnection()
    {
        var credential = new FailingCredential(
            new HttpRequestException("An error occurred while sending the request.", new IOException("Unable to read data from the transport connection.")),
            new InvalidOperationException("The token request was refused.", new InvalidOperationException("Tenant not found")));
        var row = new DeployModelRates(_ => credential);
        var log = new CapturingLog();
        int retries = 0;

        var result = await RetryDeployStep.RunAsync(() => row.RunAsync(DeployContexts.Create(), log, CancellationToken.None), _ => retries++);

        Assert.Equal(2, credential.Calls);
        Assert.Equal(1, retries);
        Assert.False(result.Succeeded);
        Assert.Contains("Tenant not found", result.Summary, StringComparison.Ordinal);
    }

    // The wrapper withholds the reason, and "see inner exception" is not a diagnosis.
    [Fact]
    public async Task TheInnerExceptionIsReportedAndNotOnlyTheWrapper()
    {
        var presence = await DeployProbe.GuardAsync(() => throw new HttpRequestException(
            "The SSL connection could not be established, see inner exception.",
            new IOException("An existing connection was forcibly closed by the remote host.")), TimeSpan.Zero);

        Assert.Contains("forcibly closed", presence.Detail, StringComparison.OrdinalIgnoreCase);
    }

    // ---- a crash, written before the app ends ------------------------------------------------

    // Fails if a crash's record loses what caught it or the exception's own text, which is all a crash leaves to go on.
    [Fact]
    public void ACrashRecordSaysWhatCaughtItAndTheException()
    {
        string described = CrashRecord.Describe(new DateTimeOffset(2026, 11, 25, 13, 5, 0, TimeSpan.FromHours(-6)), "Application.UnhandledException",
            new InvalidOperationException("Sequence contains no matching element"));

        Assert.StartsWith("2026-11-25 13:05:00 -06:00 · caught by Application.UnhandledException", described, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: Sequence contains no matching element", described, StringComparison.Ordinal);
    }

    // ---- the whole chain, outermost first -----------------------------------------------------

    // Fails if the inner exception is dropped, which leaves the screen, Logs and the turn's record naming no cause.
    [Fact]
    public void TheWholeChainIsShownOutermostFirst()
    {
        string described = FailureChain.Describe(new HttpRequestException(
            "The SSL connection could not be established, see inner exception.",
            new AuthenticationException(
                "Authentication failed because the remote party has closed the transport stream.",
                new IOException("An existing connection was forcibly closed by the remote host."))));

        int wrapper = described.IndexOf("SSL connection", StringComparison.Ordinal);
        int middle = described.IndexOf("remote party", StringComparison.Ordinal);
        int innermost = described.IndexOf("forcibly closed", StringComparison.Ordinal);

        Assert.True(wrapper >= 0, "The outermost failure is gone.");
        Assert.True(middle >= 0, "The middle of the chain is gone.");
        Assert.True(innermost >= 0, "The innermost cause is gone, which is the whole defect.");
        Assert.True(wrapper < middle && middle < innermost, $"The chain is not outermost first: {described}");
    }

    // The complete description keeps the whole inner cause, so the detail at the end of a long TLS failure is not cut away.
    [Fact]
    public void CompleteFailureDescriptionDoesNotTrimTheInnerCause()
    {
        string inner = new string('x', 240) + "\ncomplete detail";
        string described = FailureChain.DescribeComplete(
            new HttpRequestException("The SSL connection could not be established, see inner exception.", new IOException(inner)));

        Assert.EndsWith(inner, described, StringComparison.Ordinal);
    }

    // ---- a stopped cluster is told apart from a broken or unreachable one ----------------------

    public static TheoryData<Exception, bool, string> StoppedClusterCases => new()
    {
        { new HttpRequestException("No such host is known. (evedec.westus3.kusto.windows.net:443)", new SocketException((int)SocketError.HostNotFound)), true, "host not found against a Kusto host" },
        { new HttpRequestException(HttpRequestError.NameResolutionError, "Name or service not known (evedec.westus3.kusto.windows.net:443)"), true, "name resolution as .NET classifies it, against a Kusto host" },
        { new HttpRequestException("Name or service not known (evedec.westus3.kusto.windows.net:443)"), true, "Linux's words for an unresolved host, with no classification, against a Kusto host" },
        { new HttpRequestException("No such host is known. (evefunc.azurewebsites.net:443)", new SocketException((int)SocketError.HostNotFound)), false, "host not found against a host that is not Kusto" },
        { new HttpRequestException("An existing connection was forcibly closed (evedec.westus3.kusto.windows.net:443)", new SocketException((int)SocketError.ConnectionReset)), false, "another socket error against the Kusto host" },
        { new HttpRequestException("Response status code does not indicate success: 403 (Forbidden)."), false, "an unrelated HttpRequestException" },
        { new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.", new TimeoutException("timed out")), false, "a timeout" },
    };

    // A stopped cluster is read only from its host not resolving, so another failure is never blamed on a stopped cluster.
    [Theory]
    [MemberData(nameof(StoppedClusterCases))]
    public void AStoppedClusterIsRecognisedOnlyByItsHostNotResolving(Exception failure, bool stopped, string equivalenceClass)
        => Assert.True(stopped == DataExplorerStoppedFailure.Matches(failure), equivalenceClass);

    // Every banner that names a failed read says the stopped cluster in the same sentence, rather than the socket's words.
    [Fact]
    public void AStoppedClusterReadsAsOneSentence()
        => Assert.Equal(
            DataExplorerStoppedFailure.Sentence,
            LogQueryFailure.Reason(new HttpRequestException(
                "No such host is known. (evedec.westus3.kusto.windows.net:443)",
                new SocketException((int)SocketError.HostNotFound))));

    // A wrapper that copies its inner message is one cause, not two.
    [Fact]
    public void ALinkThatRepeatsTheOneBeforeItIsNotSaidTwice()
    {
        string described = FailureChain.Describe(
            new InvalidOperationException("the call was refused", new Exception("the call was refused")));

        Assert.Equal("the call was refused", described);
    }

    // The chain a lost handshake throws in practice. The socket's words are inside the IOException's,
    // so the chain reads as two causes rather than three.
    [SkippableFact]
    public void TheChainALostHandshakeThrowsReadsAsTwoCauses()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "socket error 10054 reads \"forcibly closed by the remote host\" only on Windows; Linux words it differently");

        string described = FailureChain.Describe(new HttpRequestException(
            "The SSL connection could not be established, see inner exception.",
            new IOException(
                "Unable to read data from the transport connection: An existing connection was forcibly closed by the remote host..",
                new SocketException(10054))));

        Assert.Equal(
            "The SSL connection could not be established, caused by Unable to read data from the "
            + "transport connection: An existing connection was forcibly closed by the remote host",
            described);
    }

    // Only a failure to connect counts as one, wherever it is buried, so a refusal or a function's own failure is not retried as a network blip.
    [Theory]
    [InlineData(true, "handshake")] // A lost handshake, the failure worth a second try
    [InlineData(true, "buried socket")] // A connection reset several levels below a wrapper that names no transport type
    [InlineData(false, "refusal")] // A refusal by the service, which is an answer and must not be asked again
    [InlineData(false, "function failure")] // A function that reported failure in its body, which is also an answer
    public void OnlyAFailureOfTheConnectionCountsAsOne(bool expected, string shape)
    {
        Exception exception = shape switch
        {
            "handshake" => new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new AuthenticationException("the remote party has closed the transport stream")),
            "buried socket" => new InvalidOperationException("x", new Exception("y", new SocketException(10054))),
            "refusal" => new InvalidOperationException("The client does not have authorization to perform action."),
            _ => new GenerateException("fnGenerate reported status 'Failed'.")
        };

        Assert.Equal(expected, FailureChain.IsConnectionFailure(exception));
    }

    // ---- a Submit that lost its connection is tried once more ---------------------------------

    // One dropped handshake must not cost the person the turn, so Submit gets the same second try Analyze has.
    [Fact]
    public async Task ASubmitThatLostItsConnectionIsTriedOnceMore()
    {
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new AuthenticationException("Authentication failed because the remote party has closed the transport stream.")),
            _ => Answer("it is raining"));

        var completion = await TurnRunner.RunAsync(
            Processor(handler), "will it rain?", "will it rain?", "claude-sonnet-5", "desktop");

        Assert.Equal(2, handler.Calls);
        Assert.Equal("it is raining", completion.Response);

        // The turn says so, because an answer that took two connections is evidence about the transport.
        Assert.Equal(2, completion.Attempts);
    }

    // A refusal is an answer. Asking again spends another call to be told the same thing.
    [Fact]
    public async Task ARefusalFromTheServiceIsNotTriedAgain()
    {
        var handler = new ScriptedHandler(
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden)
            {
                Content = new StringContent("{\"error\":\"no\"}")
            });

        var failed = await Assert.ThrowsAsync<TurnException>(() => TurnRunner.RunAsync(
            Processor(handler), "will it rain?", "will it rain?", "claude-sonnet-5", "desktop"));

        Assert.Equal(1, handler.Calls);
        Assert.Equal(1, failed.Attempts);
    }

    // Two tries, not more. The person is waiting, and a host that has refused the connection twice in a
    // row is not going to be talked round by a third.
    [Fact]
    public async Task ASubmitThatLosesTwoConnectionsIsReportedWithItsWholeChain()
    {
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new IOException("An existing connection was forcibly closed by the remote host.")));

        var failed = await Assert.ThrowsAsync<TurnException>(() => TurnRunner.RunAsync(
            Processor(handler), "will it rain?", "will it rain?", "claude-sonnet-5", "desktop"));

        Assert.Equal(2, handler.Calls);
        Assert.Equal(2, failed.Attempts);
        Assert.Contains("forcibly closed", failed.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---- a streamed Submit ----------------------------------------------------------------------

    private static HttpResponseMessage Streamed(params string[] lines)
        => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(string.Join("\n", lines) + "\n") };

    private const string StreamDone = "{\"done\":{\"status\":\"Succeeded\",\"output\":{\"ok\":true,\"response\":\"It is raining.\",\"model\":\"claude-sonnet-5\"}}}";

    // A streamed Submit hands each piece on as it arrives and reads the last line as the whole answer; a stream that never
    // began falls back to the whole call, and one that broke after a word was heard is a failed turn, never a second answer.
    [Theory]
    [InlineData("streamed", true, 1, "It is |raining.", "")]                   // every piece heard, then the whole answer from the last line
    [InlineData("route missing", false, 2, "", "404")]                         // the stream route refused before a word: the whole call answers
    [InlineData("cut after a word", false, 1, "It is ", "")]                   // a word was heard and the stream ended: no fallback
    public async Task ASubmitStreamsOrFallsBackOnlyBeforeItsFirstWord(string equivalenceClass, bool streamed, int calls, string heard, string fallback)
    {
        var handler = equivalenceClass switch
        {
            "streamed" => new ScriptedHandler(_ => Streamed("{\"text\":\"It is \"}", "{\"text\":\"raining.\"}", StreamDone)),
            "route missing" => new ScriptedHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("") }, _ => Answer("It is raining.")),
            _ => new ScriptedHandler(_ => Streamed("{\"text\":\"It is \"}"))
        };
        var pieces = new List<string>();
        Task Hear(string piece, System.Threading.CancellationToken _) { pieces.Add(piece); return Task.CompletedTask; }

        if (equivalenceClass == "cut after a word")
        {
            await Assert.ThrowsAsync<TurnException>(() => TurnRunner.RunAsync(
                Processor(handler), "will it rain?", "will it rain?", "claude-sonnet-5", "windows", onText: Hear));
        }
        else
        {
            var completion = await TurnRunner.RunAsync(
                Processor(handler), "will it rain?", "will it rain?", "claude-sonnet-5", "windows", onText: Hear);

            Assert.Equal(("It is raining.", streamed), (completion.Response, completion.Streamed));
            Assert.True(fallback.Length == 0 ? completion.StreamFallback.Length == 0 : completion.StreamFallback.Contains(fallback), equivalenceClass);
        }

        Assert.Equal((calls, heard), (handler.Calls, string.Join("|", pieces)));
    }

    // ---- the turn's record is tried the same way -----------------------------------------------

    // The record goes to the same host over the same handshake as Submit, so it is given the same second chance.
    [Fact]
    public async Task TheTurnsRecordIsTriedOnceMoreAfterALostConnection()
    {
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new SocketException(10054)),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"status\":\"Succeeded\",\"output\":{\"ok\":true,\"turnId\":\"t1\",\"bytes\":12}}")
            });

        var outcome = await TranscribeClient.RecordBestEffortAsync(
            TranscribeClient.Create("https://example.invalid/invoke", _ => Task.FromResult("token"), handler),
            new TurnRecord { TurnId = "t1", Prompt = "p", Response = "r" });

        Assert.Equal(2, handler.Calls);
        Assert.True(outcome.Recorded);
        Assert.Equal(2, outcome.Attempts);
    }

    // A record the function itself refused comes back as an outcome rather than an exception, so it
    // never reaches the retry at all.
    [Fact]
    public async Task ARecordTheFunctionRefusedIsNotSentTwice()
    {
        var handler = new ScriptedHandler(
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"status\":\"Succeeded\",\"output\":{\"ok\":false,\"failure\":{\"message\":\"the stream is full\"}}}")
            });

        var outcome = await TranscribeClient.RecordBestEffortAsync(
            TranscribeClient.Create("https://example.invalid/invoke", _ => Task.FromResult("token"), handler),
            new TurnRecord { TurnId = "t1", Prompt = "p", Response = "r" });

        Assert.Equal(1, handler.Calls);
        Assert.False(outcome.Recorded);
        Assert.Contains("the stream is full", outcome.Error, StringComparison.Ordinal);
    }

    // A record that could not be sent at all carries the chain, not the wrapper.
    [Fact]
    public async Task ARecordThatLostBothConnectionsReportsTheWholeChain()
    {
        var handler = new ScriptedHandler(
            _ => throw new HttpRequestException(
                "The SSL connection could not be established, see inner exception.",
                new IOException("An existing connection was forcibly closed by the remote host.")));

        var outcome = await TranscribeClient.RecordBestEffortAsync(
            TranscribeClient.Create("https://example.invalid/invoke", _ => Task.FromResult("token"), handler),
            new TurnRecord { TurnId = "t1", Prompt = "p", Response = "r" });

        Assert.Equal(2, handler.Calls);
        Assert.Contains("forcibly closed", outcome.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("see inner exception", outcome.Error, StringComparison.OrdinalIgnoreCase);
    }

    private static GenerateClient Processor(HttpMessageHandler handler)
        => new("https://example.invalid/invoke", _ => Task.FromResult("token"), handler);

    private static HttpResponseMessage Answer(string text)
        => new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{\"status\":\"Succeeded\",\"output\":{\"ok\":true,\"response\":\"" + text + "\",\"model\":\"claude-sonnet-5\"}}")
        };

    // Answers the first call with the first script, the second with the second, and every call after
    // the last with the last, so a one-entry script is "always this".
    private sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] script)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(script[Math.Min(Calls, script.Length) - 1](request));
        }
    }

    // Throws each exception in turn, one per token asked for, so a row's first call can fail differently from its second.
    // Azure's 409 on a grant is the nightly stop only when the cluster says so. Told in any other words it becomes an item of its own each night, and a real
    // refusal told as the stop would be tried again and never looked at.
    [Theory]
    [InlineData(HttpStatusCode.Conflict, "Starting", true, 1, "refused while it starts again")]
    [InlineData(HttpStatusCode.Conflict, "Stopped", true, 1, "refused while it is stopped")]
    [InlineData(HttpStatusCode.Conflict, "Running", false, 1, "refused while it runs, as when it is resized")]
    [InlineData(HttpStatusCode.Conflict, null, false, 1, "its state refused too")]
    [InlineData(HttpStatusCode.Conflict, "", false, 1, "an answer that cannot be read")]
    [InlineData(HttpStatusCode.Forbidden, "Starting", false, 0, "another refusal, which the state does not explain")]
    public async Task ARefusedGrantIsTheNightlyStopOnlyWhenTheClusterSaysSo(HttpStatusCode refused, string? state, bool stop, int asked, string equivalenceClass)
    {
        var urls = new List<string>();
        using var http = new HttpClient(new ScriptedHandler(request =>
        {
            urls.Add(request.RequestUri!.AbsolutePath);
            return state is null ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(state.Length == 0 ? "a gateway's page" : "{\"properties\":{\"state\":\"" + state + "\"}}") };
        }));
        using var refusal = new HttpResponseMessage(refused) { Content = new StringContent("not permitted in the cluster's current state") };

        string why = await RoleAssignmentPlanes.WhyRefusedAsync(http, "/subscriptions/s/resourceGroups/g/providers/Microsoft.Kusto/clusters/evedec/databases/evetestdedb", refusal, default);

        Assert.True(stop == DataExplorerStoppedFailure.NamesStop(why) && stop != why.Contains("not permitted", StringComparison.Ordinal), $"{equivalenceClass}: {why}");
        Assert.True(urls.Count == asked && urls.All(url => url.EndsWith("/clusters/evedec", StringComparison.Ordinal)), equivalenceClass);
    }

    private sealed class FailingCredential(params Exception[] failures) : TokenCredential
    {
        public int Calls { get; private set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw failures[Math.Min(Calls++, failures.Length - 1)];

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }
}

// Whether a refusal flattens into absence, asked of the SDK through a transport answering with a fixed status, and how a probe's result is narrated.
// See decision-a-probe-reports-what-it-saw-and-never-guesses.
public class ProbeAbsenceVersusRefusalTests
{
    private const string GroupId = "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/eve";

    // A readback's progress lines stay at Info after a failed deploy, so Logs does not show a working probe as an error.
    [Fact]
    public void ProbeProgressDoesNotInheritThePreviousDeployFailureLevel()
    {
        var log = new maas.Diagnostics.AppLog();
        var entries = new System.Collections.Generic.List<maas.Diagnostics.LogEntry>();
        log.EntryAdded += (_, entry) => entries.Add(entry);
        DeployProbe.Narrate(log, "saved rule matches", DeployStepPresence.NotProven("awaiting runs").Showing(
            "GET definition", "Saved definition matches"), priorDeployFailed: true);
        Assert.All(entries, entry => Assert.Equal(maas.Data.LogLevels.Info, entry.Level));
    }

    // A failed readback's summary is an Error and its request an Info, so Logs' error filter shows the finding without the request noise.
    [Fact]
    public void ProbeFailureSummaryIsErrorButItsRequestIsInfo()
    {
        var log = new maas.Diagnostics.AppLog();
        var entries = new System.Collections.Generic.List<maas.Diagnostics.LogEntry>();
        log.EntryAdded += (_, entry) => entries.Add(entry);
        DeployProbe.Narrate(log, "table missing", DeployStepPresence.Missing("nodes").Showing("GET tables"), priorDeployFailed: false);
        Assert.Equal(maas.Data.LogLevels.Error, entries[0].Level);
        Assert.Equal(maas.Data.LogLevels.Info, entries[1].Level);
    }

    // GuardAsync has to classify what it catches, because a refusal reported as Unknown would still hide the access problem.
    [Fact]
    public async Task AThrownRefusalBecomesDeniedRatherThanUnknown()
    {
        var sites = SitesAnsweringWith(
            403,
            """{"error":{"code":"AuthorizationFailed","message":"The client does not have authorization to perform action."}}""");

        var presence = await DeployProbe.GuardAsync(async () =>
            await sites.ExistsAsync("evefunc")
                ? DeployStepPresence.Exists("evefunc")
                : DeployStepPresence.Missing("evefunc"));

        Assert.Equal(DeployStepPresenceState.Denied, presence.State);
    }

    // ReadAsync exists to carry the evidence a bool cannot, so a refusal names itself and says the
    // resource is not being claimed absent.
    [Fact]
    public async Task ReadingARefusedResourceIsDeniedAndSaysTheResourceIsNotClaimedGone()
    {
        var sites = SitesAnsweringWith(
            403,
            """{"error":{"code":"AuthorizationFailed","message":"The client does not have authorization to perform action."}}""");

        var read = await DeployProbe.ReadAsync(
            () => sites.GetAsync("evefunc"),
            "GET eve/sites/evefunc",
            "evefunc",
            "deploy this step to create it");

        Assert.False(read.Found);
        Assert.Equal(DeployStepPresenceState.Denied, read.Unread!.State);

        string evidence = string.Join(" | ", read.Unread!.Evidence);
        Assert.Contains("refused", evidence, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("permission", evidence, StringComparison.OrdinalIgnoreCase);
    }

    // And the other side of the same helper: a real 404 still reads as absent, with the remedy the
    // caller supplied rather than a generic one.
    [Fact]
    public async Task ReadingAnAbsentResourceIsMissingAndCarriesTheCallersRemedy()
    {
        var sites = SitesAnsweringWith(404, "{}");

        var read = await DeployProbe.ReadAsync(
            () => sites.GetAsync("evefunc"),
            "GET eve/sites/evefunc",
            "evefunc",
            "deploy this step to create it");

        Assert.False(read.Found);
        Assert.Equal(DeployStepPresenceState.Missing, read.Unread!.State);
        Assert.Contains("deploy this step to create it", string.Join(" | ", read.Unread!.Evidence), StringComparison.Ordinal);
    }

    private static WebSiteCollection SitesAnsweringWith(int status, string body)
    {
        var options = new ArmClientOptions { Transport = new FixedTransport(status, body) };
        options.Retry.MaxRetries = 0;

        var client = new ArmClient(new FixedCredential(), "00000000-0000-0000-0000-000000000000", options);

        return client.GetResourceGroupResource(new ResourceIdentifier(GroupId)).GetWebSites();
    }

    private sealed class FixedCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    // Answers every request the same way, because the question here is what the SDK does with a
    // status, not what any particular endpoint returns.
    private sealed class FixedTransport : HttpPipelineTransport
    {
        private readonly int _status;
        private readonly string _body;

        public FixedTransport(int status, string body)
        {
            _status = status;
            _body = body;
        }

        public override Request CreateRequest() => new FixedRequest();

        public override void Process(HttpMessage message) => message.Response = new FixedResponse(_status, _body);

        public override ValueTask ProcessAsync(HttpMessage message)
        {
            Process(message);
            return default;
        }

        private sealed class FixedRequest : Request
        {
            private readonly System.Collections.Generic.Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);

            public override string ClientRequestId { get; set; } = Guid.NewGuid().ToString();

            protected override void AddHeader(string name, string value) => _headers[name] = value;

            protected override bool ContainsHeader(string name) => _headers.ContainsKey(name);

            protected override System.Collections.Generic.IEnumerable<HttpHeader> EnumerateHeaders()
            {
                foreach (var header in _headers)
                    yield return new HttpHeader(header.Key, header.Value);
            }

            protected override bool RemoveHeader(string name) => _headers.Remove(name);

            protected override bool TryGetHeader(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => _headers.TryGetValue(name, out value);

            protected override bool TryGetHeaderValues(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out System.Collections.Generic.IEnumerable<string>? values)
            {
                if (_headers.TryGetValue(name, out string? single))
                {
                    values = new[] { single };
                    return true;
                }

                values = null;
                return false;
            }

            public override void Dispose()
            {
            }
        }

        private sealed class FixedResponse : Response
        {
            private readonly System.Collections.Generic.Dictionary<string, string> _headers =
                new(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "application/json" };

            public FixedResponse(int status, string body)
            {
                Status = (int)status;
                ContentStream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(body));
            }

            public override int Status { get; }

            public override string ReasonPhrase => Status == 404 ? "Not Found" : "Forbidden";

            public override System.IO.Stream? ContentStream { get; set; }

            public override string ClientRequestId { get; set; } = Guid.NewGuid().ToString();

            protected override bool ContainsHeader(string name) => _headers.ContainsKey(name);

            protected override System.Collections.Generic.IEnumerable<HttpHeader> EnumerateHeaders()
            {
                foreach (var header in _headers)
                    yield return new HttpHeader(header.Key, header.Value);
            }

            protected override bool TryGetHeader(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) => _headers.TryGetValue(name, out value);

            protected override bool TryGetHeaderValues(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out System.Collections.Generic.IEnumerable<string>? values)
            {
                if (_headers.TryGetValue(name, out string? single))
                {
                    values = new[] { single };
                    return true;
                }

                values = null;
                return false;
            }

            public override void Dispose() => ContentStream?.Dispose();
        }
    }
}

// A probe's comparison lines: only the ones that differ are findings.
// incident-extract-stopped-when-process-began-billing
public sealed class StaleConnectionCheckTests
{
    // A failed step routes its working to ERROR so the cause is not buried under the summary line. But a
    // DIFFERS step carries one "!=" line and a dozen "==" lines, and only the "!=" one is the finding.
    [Fact]
    public void AMatchedProbeLineIsNotAFinding()
    {
        var settings = new[]
        {
            new PermanentSetting(PermanentSettingKind.Required, "activity.connection", "declared", "why"),
            new PermanentSetting(PermanentSettingKind.Required, "schedule.type", "Cron", "why")
        };

        var lines = PermanentResourceCheck.Explain(
            new System.Collections.Generic.Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["activity.connection"] = "missing",
                ["schedule.type"] = "Cron"
            },
            settings);

        var differs = lines.Single(line => line.StartsWith("activity.connection", StringComparison.Ordinal));
        var matches = lines.Single(line => line.StartsWith("schedule.type", StringComparison.Ordinal));

        Assert.False(PermanentResourceCheck.Matched(differs));
        Assert.True(PermanentResourceCheck.Matched(matches));

        Assert.Contains(PermanentResourceCheck.DifferMarker, differs, StringComparison.Ordinal);
        Assert.Contains(PermanentResourceCheck.MatchMarker, matches, StringComparison.Ordinal);

        var log = new maas.Diagnostics.AppLog();
        var entries = new List<maas.Diagnostics.LogEntry>();
        log.EntryAdded += (_, entry) => entries.Add(entry);
        DeployProbe.Narrate(log, "connection differs", DeployStepPresence.Differs("connection").Showing(matches, differs), priorDeployFailed: true);
        Assert.Equal(maas.Data.LogLevels.Error, entries[0].Level);
        Assert.All(entries.Skip(1), entry => Assert.Equal(maas.Data.LogLevels.Info, entry.Level));
    }
}

// Guards the wait for a freshly created site's host name: keep waiting while the name does not resolve, stop when the host answers anything.
// Retrying on 401 or 404 would turn a misconfiguration into a stall and a false DNS report.
public sealed class PublishHostReadinessTests
{
    private const string Host = "callhandler202601010101.scm.azurewebsites.net";

    private static readonly TimeSpan Cap = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(20);

    private static string ProbeUri => $"https://{Host}/api/deployments/latest";

    // What the transport raises when the record is not there yet. Both shapes are the same signal:
    // .NET 8 classifies it on the exception, and the inner SocketException is the layer below.
    private static HttpRequestException NameResolutionFailure()
        => new("No such host is known.", new SocketException((int)SocketError.HostNotFound));

    private static async Task<(bool Reached, RecordingHandler Handler)> WaitAsync(
        Func<int, HttpResponseMessage> respond)
    {
        int call = 0;
        var handler = new RecordingHandler((_, _) => respond(call++));

        using var http = new HttpClient(handler);
        long ticks = 0;

        bool reached = await DeployHostReadiness.WaitForHostAsync(
            http,
            ProbeUri,
            Host,
            Cap,
            Interval,
            new CapturingLog(),
            CancellationToken.None,
            getTimestamp: () => ticks,
            getElapsedTime: started => TimeSpan.FromTicks(ticks - started),
            delayAsync: (delay, token) =>
            {
                token.ThrowIfCancellationRequested();
                ticks += delay.Ticks;
                return Task.CompletedTask;
            });

        return (reached, handler);
    }

    // ---- a name that has not appeared yet is waited for --------------------------------------------

    // A wait for a new host keeps asking through DNS failures, since a just-made resource takes a while to resolve.
    [Fact]
    public async Task ADnsFailureIsRetriedUntilTheHostAnswers()
    {
        var (reached, handler) = await WaitAsync(call => call < 2
            ? throw NameResolutionFailure()
            : new HttpResponseMessage(HttpStatusCode.OK));

        Assert.True(reached, "The wait gave up on a host that resolved on the third attempt.");
        Assert.Equal(3, handler.Requests.Count);
    }

    // The .NET 8 classification, which is what a real HttpClient raises rather than what a stub
    // constructs. Both have to count, or the retry works in the test and not in production.
    [Fact]
    public void TheDotNetEightNameResolutionErrorCounts()
    {
        Assert.True(DeployHostReadiness.IsNameResolutionFailure(
            new HttpRequestException(HttpRequestError.NameResolutionError, "No such host is known.")));

        Assert.True(DeployHostReadiness.IsNameResolutionFailure(NameResolutionFailure()));
    }

    // ---- a host that resolved is never retried -----------------------------------------------------

    // The half that keeps this from becoming a five-minute sleep in front of a real failure. An
    // authentication answer proves the name resolved, which is the only thing being waited for.
    [Fact]
    public async Task AnUnauthorizedAnswerEndsTheWaitImmediately()
    {
        var (reached, handler) = await WaitAsync(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        Assert.True(reached);
        Assert.Single(handler.Requests);
    }

    // ---- anything that is not DNS fails now --------------------------------------------------------

    // A refused connection is a different problem and retrying it for minutes would report it as a
    // DNS one. It leaves by the same door it came in.
    [Fact]
    public async Task ATransportFailureThatIsNotDnsIsNotSwallowed()
    {
        var handler = new RecordingHandler((_, _)
            => throw new HttpRequestException("Connection refused.", new SocketException((int)SocketError.ConnectionRefused)));

        using var http = new HttpClient(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => DeployHostReadiness.WaitForHostAsync(
            http, ProbeUri, Host, Cap, Interval, new CapturingLog(), CancellationToken.None));

        Assert.Single(handler.Requests);
    }

    // ---- the cap is real ---------------------------------------------------------------------------

    // A name that never appears has to end as a reported failure rather than as a hang. The caller
    // turns false into a red row naming the host and the cap.
    [Fact]
    public async Task AnUnresolvableHostGivesUpAtTheCap()
    {
        var (reached, handler) = await WaitAsync(_ => throw NameResolutionFailure());

        Assert.False(reached, "The wait never gave up on a name that does not resolve.");
        Assert.True(handler.Requests.Count >= 1, "The wait returned without trying at all.");
    }
}
