using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System;
using Azure.Core;
using Xunit;
using maas.Data;
using maas.Diagnostics;
using maas.Providers;
using maas.Deploy;

namespace maas.Tests;

// The event hub is reached by identity and by nothing else: eve-documentation/DECISIONS.md#decision-records-reach-data-explorer-through-an-event-hub.
// Checked against the type rather than the source, so a connection-string constructor fails here however it is spelled.
public class EventHubIdentityTests
{
    // Every way to build send_event, the desktop's constructor and the function app's factory, takes a credential, and the rest are addresses
    // and a timeout; a connection string would have to arrive as one of the addresses.
    [Fact]
    public void NoSenderCanBeBuiltWithAKey()
    {
        var ways = typeof(SendEvent).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Cast<MethodBase>()
            .Concat(typeof(SendEvent).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(method => method.ReturnType == typeof(SendEvent)))
            .ToArray();

        Assert.Equal(3, ways.Length);
        Assert.All(ways, way =>
        {
            var parameters = way.GetParameters();
            Assert.Single(parameters, parameter => parameter.ParameterType == typeof(TokenCredential));
            Assert.All(parameters.Where(parameter => parameter.ParameterType != typeof(TokenCredential)), parameter =>
                Assert.Contains(parameter.ParameterType, new[] { typeof(string), typeof(Func<string>), typeof(TimeSpan), typeof(global::Azure.Messaging.EventHubs.Producer.EventHubProducerClientOptions) }));
        });
    }

    // A sender cannot be made without a namespace, a hub and a credential, so a misconfigured app fails at start rather than at the first turn.
    [Fact]
    public void ASenderRefusesToExistWithoutAnAddressOrACredential()
    {
        var credential = new StubCredential();

        Assert.Throws<ArgumentNullException>(() => new SendEvent(null!, "ns.servicebus.windows.net", "hub"));
        Assert.Throws<ArgumentException>(() => new SendEvent(credential, " ", "hub"));
        Assert.Throws<ArgumentException>(() => new SendEvent(credential, "ns.servicebus.windows.net", " "));
        Assert.Throws<ArgumentNullException>(() => SendEvent.WithoutRetries(null!, () => "ns.servicebus.windows.net", () => "hub", TimeSpan.FromSeconds(30)));
    }

    // Each record of a send is stamped with the kind it was given, which is how Data Explorer routes it to its table.
    [Theory]
    [InlineData(SendEvent.TranscriptKind, "a transcript reaches Transcripts")]
    [InlineData(SendEvent.LogKind, "a log line reaches Logs")]
    [InlineData(SendEvent.CostKind, "a model call's cost reaches Costs")]
    public void EveryRecordCarriesTheKindItWasSentAs(string kind, string equivalenceClass)
        => Assert.True(System.Text.Json.Nodes.JsonNode.Parse(SendEvent.Encode(new { TurnId = "t1" }, kind))![SendEvent.RecordKindField]!.GetValue<string>() == kind, equivalenceClass);

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, System.Threading.CancellationToken cancellationToken)
            => new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, System.Threading.CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }
}

// Deploy All and one pressed step apply the same rule to a failed step's outputs:
// eve-documentation/DECISIONS.md#incident-a-single-deploy-step-recorded-nothing.
public class DeployResultWriteTests
{
    // A deploy with no failed step withholds no outputs, so every step's result is recorded.
    [Fact]
    public void ARunWithNoFailuresWithholdsNothing()
    {
        Assert.Empty(DeployResultWrite.WithheldStepIds([]));
        Assert.Empty(DeployResultWrite.WithheldStepIds(null));
    }

    // A failed step's outputs are withheld from the deployment record, so a half-made resource is not recorded as made.
    [Fact]
    public void AFailedStepsOutputsAreWithheld()
    {
        string[] withheld = DeployResultWrite.WithheldStepIds(["azure-call-handler-code"]);

        Assert.Equal(["azure-call-handler-code"], withheld);
    }

    // A step cancelled before it confirmed carries its last value forward rather than being withheld, so a cancelled deploy keeps what worked.
    [Fact]
    public void ACancelledStepIsNotWithheld()
    {
        string[] withheld = DeployResultWrite.WithheldStepIds(["azure-data-explorer", "azure-call-handler-code"], ["azure-data-explorer"]);

        Assert.Equal(["azure-call-handler-code"], withheld);
    }

    // The two callers collect failures differently, so blanks and repeats cannot be allowed to make
    // the same run withhold a different set depending on which button was pressed.
    [Fact]
    public void BlanksAndRepeatsCannotMakeTheTwoPathsDisagree()
    {
        string[] withheld = DeployResultWrite.WithheldStepIds(
            [" azure-call-handler-code ", "azure-call-handler-code", "", "   ", null, "AZURE-CALL-HANDLER-CODE"]);

        Assert.Equal(["azure-call-handler-code"], withheld);
    }
}

// The call handler and the factory apply ARM role assignments under their own identities, so every role
// they are handed has to be one ARM can resolve.
public sealed class ManagedIdentityArmRoleTests
{
    private static DeployContext Context() => DeployContexts.Create();

    // Everything the ARM applier is handed must resolve to a role definition, or a Role Assignment row fails on a
    // name ARM has never heard of; the other planes name their roles in their own vocabularies.
    [Theory]
    [InlineData("role-assignment-call-handler-storage")] // the call handler's package and host storage
    [InlineData("role-assignment-call-handler-event-hub")] // the call handler narrates and Transcribe sends
    [InlineData("role-assignment-data-factory-resource-group")] // the costs pipeline reads Cost Management for the group
    [InlineData("role-assignment-data-factory-key-vault")] // the costs pipeline reads the admin key
    [InlineData("role-assignment-call-handler-data-explorer")] // Prepare reads and starts the cluster as the function app, on a row that also grants database roles
    public void EveryRoleTheArmApplierIsHandedIsDeclaredAsAnArmRole(string step)
    {
        var declared = DeployManifest.Roles().Select(role => role.Name).ToArray();
        var grants = DeployAccess.GrantsFrom(step, Context());

        Assert.NotEmpty(grants);
        foreach (var grant in grants)
            Assert.Contains(grant.Role, declared, StringComparer.OrdinalIgnoreCase);
    }
}

// A sink that refuses every write, which is what an identity without the Data Sender role gets.
internal sealed class RefusingLogSink : IAppLogSink
{
    public int Attempts { get; private set; }

    public Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
    {
        Attempts++;

        throw new UnauthorizedAccessException("Unauthorized access. 'Send' claim(s) are required to perform this operation.");
    }
}

// Narrating is not the job: a turn whose log cannot reach Logs still runs to its end.
public sealed class ARefusedLogSinkCostsNoTurnTests
{
    private static AppLog RefusedLog(out RefusingLogSink sink)
    {
        var log = new AppLog { Component = LogTypes.Windows };
        sink = new RefusingLogSink();
        log.StreamTo(sink);
        return log;
    }

    // Drains happen on a background task, so the assertions wait for the refusal rather than racing it.
    private static async Task<bool> WaitForRefusalAsync(RefusingLogSink sink)
    {
        for (int attempt = 0; attempt < 100 && sink.Attempts == 0; attempt++)
            await Task.Delay(20);

        return sink.Attempts > 0;
    }

    // A turn still runs when the log sink refuses its lines, so a logging outage never stops a conversation.
    [Fact]
    public async Task TheTurnStillRunsWhenItsNarrationCannotBeSent()
    {
        var log = RefusedLog(out var sink);

        var commands = new List<TurnConfigurationCapture>();

        Task Capture(TurnConfigurationCapture row, CancellationToken _)
        {
            commands.Add(row);
            return Task.CompletedTask;
        }

        // INFO narration is dropped before any sink sees it, so the sink is put under load with the
        // level a failing turn actually sends.
        log.Error("The turn could not be answered.");
        Assert.True(await WaitForRefusalAsync(sink), "The sink was never asked to write, so nothing was refused.");

        // No processor, so Submit fails: the harsher case, and the one where the most is narrated.
        var outcome = await TurnRunner.RunBestEffortAsync(
            processor: null,
            personPrompt: "when is the oil change due",
            enrichedPrompt: "when is the oil change due",
            model: "submit-model",
            channel: "windows",
            turnId: "turn-refused-sink",
            log: log,
            writeConfiguration: Capture);

        // The turn ran to its end and did its work with a sink that refuses everything attached.
        Assert.Single(commands);
        Assert.Equal("written", outcome.ConfigurationOutcome);
    }

    // A sink that refuses lines raises SinkFailed, so a broken log is seen rather than silently lost.
    [Fact]
    public async Task ARefusedSinkIsReportedRatherThanSwallowed()
    {
        var log = RefusedLog(out var sink);

        Exception? reported = null;
        log.SinkFailed += (_, ex) => reported = ex;

        log.Error("A line nothing can send.");

        Assert.True(await WaitForRefusalAsync(sink), "The sink was never asked to write, so nothing was refused.");

        for (int attempt = 0; attempt < 100 && reported == null; attempt++)
            await Task.Delay(20);

        Assert.NotNull(reported);
    }

    // Reaching the Event Hub is asked again for what passes, a lost name lookup among them, and not for what fails the same way every time.
    [Theory]
    [InlineData("dns", true)] // a name the network could not resolve for a moment, wrapped as the client wraps it
    [InlineData("sign-in", true)] // a secret Entra has not spread everywhere yet
    [InlineData("transient", true)] // a failure the client itself calls transient
    [InlineData("missing hub", false)] // a hub that does not exist fails the same way every time
    public void Reaching_the_Event_Hub_is_asked_again_for_what_passes(string failure, bool retries)
    {
        Exception exception = failure switch
        {
            "dns" => new global::Azure.Messaging.EventHubs.EventHubsException(false, "records", "No such host is known.", global::Azure.Messaging.EventHubs.EventHubsException.FailureReason.GeneralError,
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound)),
            "sign-in" => new global::Azure.Identity.AuthenticationFailedException("refused"),
            "transient" => new global::Azure.Messaging.EventHubs.EventHubsException(true, "records"),
            _ => new global::Azure.Messaging.EventHubs.EventHubsException(false, "records", global::Azure.Messaging.EventHubs.EventHubsException.FailureReason.ResourceNotFound)
        };
        Assert.Equal(retries, EventHubConnectRetry.Retries(exception));
    }
}
