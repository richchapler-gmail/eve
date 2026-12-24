namespace maas.DeployFromGitHub;

// One wait for a stopped Data Explorer, shared by every row that failed while it was down, since rows run side by side and one start is enough.
internal sealed class ResumeDataExplorer(Func<Task<bool>> resume)
{
    private readonly object _gate = new();
    private Task<bool>? _wait;
    private DateTimeOffset _resumedAt = DateTimeOffset.MinValue;

    // True when the cluster stopped while the row ran, whether this row waited it out or another row's wait ended first.
    public async Task<bool> RanIntoStopAsync(DateTimeOffset rowStarted)
    {
        Task<bool> wait;
        lock (_gate)
        {
            if (_resumedAt >= rowStarted)
                return true;
            if (_wait is null || _wait.IsCompleted)
                _wait = WaitAsync();
            wait = _wait;
        }

        return await wait;
    }

    private async Task<bool> WaitAsync()
    {
        // Off the caller's lock before anything is asked.
        await Task.Yield();
        bool resumed = await resume();
        if (resumed)
        {
            lock (_gate)
                _resumedAt = DateTimeOffset.UtcNow;
        }

        return resumed;
    }
}
