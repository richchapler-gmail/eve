using System.Net;
using System.Net.Http;
using System.Text;

namespace maas.Tests;

// Answers every request with the test's own reply, for the client tests that need a transport and nothing more.
internal sealed class ScriptedHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => respond(request);
}

// A clock whose every delay ends at once and moves the time on by its length, so a wait of minutes is tested in none.
internal sealed class SkippingClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        _now += dueTime;
        callback(state);
        return new EndedTimer();
    }

    private sealed class EndedTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

// Shared plumbing for the deploy guards that assert on the wire.
// The deploy engine's HTTP paths are linked in, so the tests drive the real code and record what it sent.
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _respond;

    public RecordingHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond)
    {
        _respond = respond;
    }

    public List<RecordedRequest> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);

        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!.ToString(), body));

        return _respond(request, body);
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

internal sealed record RecordedRequest(HttpMethod Method, string Uri, string Body);

// A context whose derived names are predictable, so an assertion can name the exact URI the deploy
// engine should have produced.
internal static class DeployContexts
{
    public const string SubscriptionId = "00000000-0000-0000-0000-0000000000ff";
    // Fourteen digits, matching GenerateTimestamp.Format, because a fixture in a shape the app cannot produce tests nothing.
    public const string Timestamp = "20260101010101";

    public static maas.Deploy.DeployContext Create()
        => new(
            TenantId: "11111111-2222-3333-4444-555555555555",
            SubscriptionId: SubscriptionId,
            Timestamp: Timestamp,
            Location: "westus3",
            AppRegistrationPrefix: "appregistration",
            FoundryAccountPrefix: "foundry",
            FoundryProjectName: "proj-default",
            PermanentPrefix: "eve")
        {
            // API Management requires a publisher, which a real deploy reads from the local settings file.
            PublisherName = "Alex Doe",
            PublisherEmail = "alex@contoso.com"
        };

    // Prod as appsettings.json declares it, its own group and a test copy beside it that shares its parents, so what only prod builds is built in a
    // test: incident-a-branch-only-instance-cannot-prove-what-only-prod-builds
    public static maas.Deploy.DeployContext Prod()
        => Create() with
        {
            DeclaredResourceGroupName = "everg",
            TestDeployPrefix = "evetest",
            TestDeployStorageAccountName = "evetestst",
            TestDeployDeclaredResourceGroupName = "evetestrg",
            TestDeploySharedParentsPrefix = "eve",
            TestDeploySharedParentsResourceGroupName = "everg"
        };

    // The test copy a branch's test deploy writes, made from prod's context as eve-deploy makes it.
    public static maas.Deploy.DeployContext TestCopy() => Prod().AsTestDeploy().ForGitHubDeploy();
}

// A step log that keeps every line, so a test can assert on what the deploy engine reported.
internal sealed class CapturingLog : maas.Deploy.IDeployStepLog
{
    public List<string> Lines { get; } = new();

    public void Step(string message) => Lines.Add($"step: {message}");

    public void Detail(string message) => Lines.Add($"detail: {message}");

    public void Success(string message) => Lines.Add($"success: {message}");

    public void Error(string message) => Lines.Add($"error: {message}");

    public void Warning(string message) => Lines.Add($"warning: {message}");
}

