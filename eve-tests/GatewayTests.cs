using maas.Gateway;

namespace maas.Tests;

// Eve Gateway's pass over its jobs: what one failing job does to the others decides whether a broken folder read stops every other local job.
public sealed class GatewayTests
{
    private sealed class Job(string name, Exception? failure = null) : IGatewayJob
    {
        public string Name => name;

        public bool Ran { get; private set; }

        public Task RunAsync(CancellationToken cancellationToken)
        {
            Ran = true;
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    [Fact]
    public async Task AJobThatFailsIsReportedAndTheRestStillRun()
    {
        var first = new Job("Read Folder", new InvalidOperationException("folder gone"));
        var second = new Job("Read Inbox");

        var results = await RunPass.RunAsync([first, second], CancellationToken.None);

        Assert.True(second.Ran);
        Assert.Equal([new JobResult("Read Folder", false, "folder gone"), new JobResult("Read Inbox", true, "")], results);
    }

    [Fact]
    public async Task AStoppedServiceStopsThePass()
    {
        // Cancellation is the service stopping, not a job failing, so it ends the pass rather than being reported.
        var job = new Job("Read Folder", new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunPass.RunAsync([job], CancellationToken.None));
    }
}
