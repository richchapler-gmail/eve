namespace maas.Data;

// What a desktop view that reads Data Explorer does before reading, so "not configured" is said only for a setting that is genuinely missing.
public enum DataExplorerViewState
{
    // The store is built and nothing is resolving: read.
    Read,

    // Prepare is starting the cluster: the view says so in one line, the footer carries the progress, and the view reloads when it is ready.
    WaitForPrepare,

    // Sign-in or the live read of the deployment has not finished, so the store may yet be built: the view reloads when it is.
    WaitForStartup,

    // Startup has finished and nobody is signed in.
    SignInNeeded,

    // Startup has finished, someone is signed in, and no query URI is recorded or found live.
    NotConfigured
}

// What a person is shown when Prepare's blocking item fails, decided by whether the store itself answers.
public enum PrepareFailureNotice
{
    // The store answers, so nothing is blocked: the failure goes to Logs and one line in the footer.
    Quiet,

    // The store does not answer either, and nothing waits on it: one line in the footer, and the next prompt asks Prepare again.
    Footer,

    // The store does not answer either, and a prompt is waiting on it, so the footer says Prepare's sentence and the prompt is held.
    HoldPrompt,
}

// What one cheap read of the store found before a turn.
public enum DataExplorerProbe
{
    // No store is built, so nothing was read; the turn's stages say so themselves.
    NotConfigured,

    Answered,

    // The cluster's host does not resolve, which is how a stopped cluster fails.
    Stopped,

    // Any other failure, which Prepare cannot fix; the turn's stages report it.
    Failed
}

// eve-documentation/DECISIONS.md#decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready
public static class DataExplorerReadiness
{
    public const string WaitingForPrepareLine = "Waiting for Azure Data Explorer to start; this view reloads when it is running.";
    public const string WaitingForStartupLine = "Waiting for sign-in and MaaS's resources; this view reloads when they are ready.";
    public const string SignInNeededLine = "Nobody is signed in, so Data Explorer cannot be read. Sign in from the Deploy page.";

    public const string ProbeQuery = "print Ready = 1";

    // The store being built does not mean it can answer: while Prepare resolves, a read would only fail on the stopped host.
    public static DataExplorerViewState ForView(bool storeBuilt, bool prepareBlocked, bool startupSettled, bool signedIn)
    {
        if (prepareBlocked)
            return DataExplorerViewState.WaitForPrepare;

        if (storeBuilt)
            return DataExplorerViewState.Read;

        if (!startupSettled)
            return DataExplorerViewState.WaitForStartup;

        return signedIn ? DataExplorerViewState.NotConfigured : DataExplorerViewState.SignInNeeded;
    }

    // The line a view shows for each state but Read; the not-configured line is the view's own, since each names its own missing piece.
    public static string LineFor(DataExplorerViewState state, string notConfiguredLine)
        => state switch
        {
            DataExplorerViewState.WaitForPrepare => WaitingForPrepareLine,
            DataExplorerViewState.WaitForStartup => WaitingForStartupLine,
            DataExplorerViewState.SignInNeeded => SignInNeededLine,
            DataExplorerViewState.NotConfigured => notConfiguredLine,
            _ => string.Empty
        };

    // A wait is said once, on the footer's bar, and the page's own line says nothing until it has a result; what will not come without a sign-in or a
    // deploy stays on the page.
    public static bool IsWaiting(DataExplorerViewState state)
        => state is DataExplorerViewState.WaitForPrepare or DataExplorerViewState.WaitForStartup;

    public static string PageStatusLine(DataExplorerViewState state, string? line)
        => IsWaiting(state) ? string.Empty : line ?? string.Empty;

    // A failed Prepare stops a person only when the store does not answer and a prompt is waiting on it; no store to ask counts as not answering.
    // eve-documentation/DECISIONS.md#decision-only-a-waiting-prompt-is-held-while-data-explorer-starts
    public static PrepareFailureNotice ForPrepareFailure(DataExplorerProbe probe, bool promptWaiting)
        => probe == DataExplorerProbe.Answered ? PrepareFailureNotice.Quiet
            : promptWaiting ? PrepareFailureNotice.HoldPrompt
            : PrepareFailureNotice.Footer;

    // The footer's line for a Prepare failure the store answered past; the sentence itself is Prepare's.
    public static string QuietPrepareFailureLine(string failure)
        => string.IsNullOrWhiteSpace(failure)
            ? "Prepare failed, but Azure Data Explorer answers, so nothing waits on it."
            : $"Prepare failed, but Azure Data Explorer answers, so nothing waits on it. {failure.Trim()}";
}
