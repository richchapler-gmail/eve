using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Deploy;
using Xunit;

namespace maas.Tests;

// Covers cancellation lifetime behavior when a run is superseded.
// See eve-documentation/DECISIONS.md#incident-a-superseded-run-must-cancel-without-disposing.
public sealed class CancellationLifetimeTests
{
    // RunCancellation rests on this: Token is a struct captured at construction, so it is the one
    // read that cannot throw no matter what has happened to the run, including a lazy read after disposal.
    [Fact]
    public void TokenIsReadableAfterDisposal()
    {
        var cancellation = new RunCancellation();
        CancellationToken before = cancellation.Token;

        cancellation.Dispose();

        // The same token, still readable, as many times as anything asks.
        Assert.Equal(before, cancellation.Token);
        Assert.Equal(before, cancellation.Token);
    }

    // A DISPOSED RUN READS AS CANCELLED. Callers ask this to decide whether to apply a result, and
    // a run that is over must not apply anything.
    [Fact]
    public void IsCancellationRequestedIsTrueAfterDisposal()
    {
        var cancellation = new RunCancellation();

        Assert.False(cancellation.IsCancellationRequested);

        cancellation.Dispose();

        Assert.True(cancellation.IsCancellationRequested);
    }

    // A token taken before Stop is pressed must still see the stop, or a run already under way would ignore it.
    [Fact]
    public void CancelIsObservedThroughTheCapturedToken()
    {
        var cancellation = new RunCancellation();
        CancellationToken token = cancellation.Token;

        cancellation.Cancel();

        Assert.True(token.IsCancellationRequested);
        Assert.True(cancellation.IsCancellationRequested);
    }

    // A finally can run after an earlier path has already cleaned up, and the caller must not have to
    // reason about being second.
    [Fact]
    public void DisposeIsIdempotent()
    {
        var cancellation = new RunCancellation();

        cancellation.Dispose();
        cancellation.Dispose();

        Assert.True(cancellation.IsDisposed);
    }

    // A supersede and the owner's dispose can land in either order, and neither may throw; the window between them is RunCancellation's catch.
    [Theory]
    [InlineData(true)]  // the supersede cancels, then the owner disposes
    [InlineData(false)] // the owner disposes, then a late supersede cancels
    public void CancelAndDisposeInEitherOrderNeitherThrows(bool cancelFirst)
    {
        var cancellation = new RunCancellation();

        if (cancelFirst)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
        else
        {
            cancellation.Dispose();
            cancellation.Cancel();
        }

        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(cancellation.IsDisposed);
    }
}
