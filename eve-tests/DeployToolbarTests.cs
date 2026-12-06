using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace eve.Tests;

// What opening a tab does on the UI thread, through TabOpenWork because MainWindow cannot be constructed by a test.
public class DeployToolbarTests
{
    // Deploy shows first and then does only local work, completing synchronously so no read or confirmation can start on open.
    [Fact]
    public async Task OpeningDeployOnlyShowsAndSeedsKnownValuesWithoutExternalWork()
    {
        var events = new List<string>();

        Task open = TabOpenWork.OpenDeployAsync(
            () => events.Add("shown"),
            () => events.Add("known values filled"),
            () => events.Add("known rows seeded"));

        Assert.True(open.IsCompletedSuccessfully);
        await open;
        Assert.Equal(["shown", "known values filled", "known rows seeded"], events);
    }

    // Tabs that read after opening must make the panel visible before the unfinished read can hold the continuation.
    [Theory]
    [InlineData("Configure")] // any tab: the name is only a label to ShowThenRunAsync
    public void A_tab_open_seam_shows_the_tab_before_work_that_has_not_finished(string tab)
    {
        using var singleThread = new SingleThreadSynchronizationContext();
        var unfinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new List<string>();
        Task open = Task.CompletedTask;

        singleThread.Run(() =>
        {
            open = TabOpenWork.ShowThenRunAsync(
                () => events.Add($"{tab} shown"),
                () =>
                {
                    events.Add($"{tab} work started");
                    return unfinished.Task;
                });
        });

        Assert.False(open.IsCompleted);
        Assert.Equal([$"{tab} shown", $"{tab} work started"], events);
    }

    private sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
    {
        private SynchronizationContext? _previous;

        public void Run(Action action)
        {
            _previous = Current;
            SetSynchronizationContext(this);
            try
            {
                action();
            }
            finally
            {
                SetSynchronizationContext(_previous);
            }
        }

        public void Dispose() => SetSynchronizationContext(_previous);
    }
}
