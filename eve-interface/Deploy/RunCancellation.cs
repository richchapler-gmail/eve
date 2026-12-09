using System;
using System.Threading;


namespace maas.Deploy;

// One run's cancellation, with the token captured once and disposal left to the run that created it: eve-documentation/DECISIONS.md#incident-a-superseded-run-must-cancel-without-disposing.
// Cancel and IsCancellationRequested stay quiet after disposal, because a disposed run has already stopped.
internal sealed class RunCancellation : IDisposable
{
    private readonly CancellationTokenSource _source = new();

    // Volatile because Dispose runs on the UI thread while Cancel can be reached from the pool; a stale false would touch a disposed source.
    private volatile bool _disposed;

    public RunCancellation()
    {
        // Captured once, because reading Token off a disposed source throws; later readers get a copy of this struct.
        Token = _source.Token;
    }

    public CancellationToken Token { get; }

    // True when this run has been asked to stop or is already over, so a disposed run reads as cancelled.
    // The flag does the work because a disposed source answers false; the catch covers disposal landing between the flag and the forward.
    public bool IsCancellationRequested
    {
        get
        {
            if (_disposed)
                return true;

            try
            {
                return _source.IsCancellationRequested;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }

    public bool IsDisposed => _disposed;

    // Ask this run to stop; safe on a run already stopped, cancelled or disposed.
    // The catch covers Dispose landing after the flag check, a window nothing short of a lock could close.
    public void Cancel()
    {
        if (_disposed)
            return;

        try
        {
            _source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run ended while we were asking it to. It is stopped either way.
        }
    }

    // Called by the run that created this, in its own finally, once its work has joined.
    // Idempotent, because a finally can run after an earlier path has already cleaned up.
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _source.Dispose();
    }
}
