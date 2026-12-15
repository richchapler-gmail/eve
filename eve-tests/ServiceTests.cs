using maas.Service;

namespace maas.Tests;

// The service's pass over its jobs: what one failing job does to the others decides whether a broken folder read stops every other local job.
public sealed class ServiceTests
{
    private sealed class Job(string name, Exception? failure = null) : IServiceJob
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

    // The person's rows run once a day, so a pass every five minutes does not sign the owner in and run them every time.
    [Theory]
    [InlineData(null, true)]   // never run on this device
    [InlineData(23.9, false)]  // ran less than a day ago
    [InlineData(24.0, true)]   // a day has passed
    public void ThePersonsRowsRunOnceADay(double? hoursAgo, bool due)
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(due, DeployPersonRows.IsDue(hoursAgo is null ? null : now.AddHours(-hoursAgo.Value), now));
    }
}
