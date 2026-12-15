using System.Diagnostics;
using System.Text.Json;

namespace maas.Service;

// Deploy All's rows only a person can run, the app registration, the users group, GitHub's identity and its grants and the keys, run as the owner
// signed in to the Azure CLI on this device, since GitHub's identity cannot make itself; it writes its rows to Logs as GitHub's run does.
// It runs when GitHub does, on a new commit to main and nightly, so these rows deploy with the rest.
public sealed class DeployPersonRows(string deployExecutable, string tenantId, string subscriptionId, string repository, Func<DateTimeOffset> now) : IServiceJob
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private static readonly HttpClient GitHub = new() { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "eve-service" } } };

    private DateTimeOffset? _lastSucceeded;
    private string? _lastCommit;

    public string Name => "Deploy Person Rows";

    // Due on main's first commit since the last run, or a day after it, as GitHub's deploy runs on a merge and at night.
    public static bool IsDue(string? lastCommit, string? mainCommit, DateTimeOffset? lastSucceeded, DateTimeOffset now)
        => lastSucceeded is null || now - lastSucceeded.Value >= Interval || (mainCommit is not null && mainCommit != lastCommit);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string? mainCommit = await MainCommitAsync(cancellationToken);
        if (!IsDue(_lastCommit, mainCommit, _lastSucceeded, now()))
            return;

        var start = new ProcessStartInfo(deployExecutable, ["person", "none"]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["AZURE_TENANT_ID"] = tenantId;
        start.Environment["AZURE_SUBSCRIPTION_ID"] = subscriptionId;
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{deployExecutable} could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy person exited {process.ExitCode}: {LastLine(await error) ?? LastLine(await output)}");
        _lastSucceeded = now();
        _lastCommit = mainCommit;
    }

    // main's newest commit, read from GitHub; when GitHub cannot be read, the nightly run still comes due.
    private async Task<string?> MainCommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await GitHub.GetAsync($"https://api.github.com/repos/{repository}/commits/main", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.GetProperty("sha").GetString();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException { InnerException: TimeoutException } or JsonException)
        {
            return null;
        }
    }

    private static string? LastLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
