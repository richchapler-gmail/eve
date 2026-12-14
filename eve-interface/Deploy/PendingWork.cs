using System;

namespace maas.Deploy;

public enum PendingKind { None, Update, Test, Deploy }

// What the one bar under the header says is left to do, yellow while it waits on a press and blue while an update runs: the first of a newer build, tests that have not passed on this one, and a deploy Azure has not
// taken, since each needs the one before it; its one press does that and everything after it.
public sealed record PendingWork(PendingKind Kind, string Title, string Message, string Action)
{
    public static readonly PendingWork None = new(PendingKind.None, string.Empty, string.Empty, string.Empty);

    // A newer build installs on its own after a wait unless put off, so a push is taken without a press; put off, the press installs it.
    public const string UpdateLater = "Update Later";
    public const string UpdateNow = "Update Now";
    public static readonly TimeSpan UpdateWait = TimeSpan.FromMinutes(1);

    // A deploy of this build already ran on its own and did not finish, so it waits on a press: running it again on a timer failed the same rows
    // every minute and a half and wrote nothing new.
    public const string DeployFailedTitle = "DEPLOY INCOMPLETE:";

    public bool Counts => Kind == PendingKind.Update || (Kind == PendingKind.Deploy && Title != DeployFailedTitle);

    // A deploy Azure has not taken runs on its own after the same minute, Deploy Now starting it at once.
    public static TimeSpan Wait(PendingKind kind) => UpdateWait;

    // The bar's words while a newer build or a deploy waits: that it waits on a run in progress, or how long until it starts, with no leading zero.
    public static string Countdown(string message, TimeSpan left, bool busy, PendingKind kind = PendingKind.Update)
    {
        string doing = kind == PendingKind.Deploy ? "deploying" : "updating";
        return busy ? $"{message}: {doing} when the run in progress ends"
            : $"{message}: {doing} in {(int)Math.Max(0, left.TotalMinutes)}:{Math.Max(0, left.Seconds):00}";
    }

    // The bar while the update itself runs, with nothing to press; the build is named when it is known.
    public static PendingWork Updating(string? build)
        => new(PendingKind.Update, "UPDATING:", build is { Length: > 0 } ? $"Build {build}" : "a newer build", string.Empty);

    public static PendingWork Decide(
        string? offeredBuild, string? offeredBranch, string running,
        string? testSource, string? testedSource, bool testedPassed,
        string? deploySource, string? deployedSource, string? attemptedSource = null)
    {
        if (DesktopPackage.IsNewer(offeredBuild, running))
            return new(PendingKind.Update, "UPDATES AVAILABLE:", $"Build {offeredBuild}", UpdateLater);
        if (testSource is not null && !string.Equals(testSource, testedSource, StringComparison.Ordinal))
            return new(PendingKind.Test, "TEST PENDING:", $"Build {running}", "Test and Deploy");
        if (testSource is not null && !testedPassed)
            return new(PendingKind.Test, "TEST PENDING:", $"Build {running}, whose tests failed", "Test and Deploy");
        if (DeploySource.IsDue(deploySource, deployedSource))
            return string.Equals(deploySource, attemptedSource, StringComparison.Ordinal)
                ? new(PendingKind.Deploy, DeployFailedTitle, $"Build {running}: rows failed, see Deploy", "Deploy Now")
                : new(PendingKind.Deploy, "DEPLOY PENDING:", $"Build {running}", "Deploy Now");
        return None;
    }
}
