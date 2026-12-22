namespace maas.Service;

// main's newest commit and the build its manifest names, read from GitHub; null when GitHub cannot be read, so a job waits for the next pass.
public static class GitHubMain
{
    private static readonly HttpClient GitHub = new() { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "eve-service" } } };

    // Read by git rather than GitHub's API, which allows sixty unsigned calls an hour; two jobs reading it every five minutes, and Check for Updates
    // between, run past that and read as a failed update.
    public static async Task<string?> CommitAsync(string repository, CancellationToken cancellationToken)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("git", ["ls-remote", $"https://github.com/{repository}.git", "refs/heads/main"])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
            };
            using var git = System.Diagnostics.Process.Start(start);
            if (git is null)
                return null;
            string output = await git.StandardOutput.ReadToEndAsync(cancellationToken);
            await git.WaitForExitAsync(cancellationToken);
            return git.ExitCode == 0 ? CommitOf(output) : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    // ls-remote answers "<sha>\trefs/heads/main"; anything else is no answer.
    public static string? CommitOf(string lsRemote)
        => System.Text.RegularExpressions.Regex.Match(lsRemote ?? string.Empty, "^([0-9a-f]{40})\\trefs/heads/main", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } commit ? commit.Groups[1].Value : null;

    public static async Task<string?> BuildAsync(string repository, string commit, CancellationToken cancellationToken)
    {
        try
        {
            string manifest = await GitHub.GetStringAsync($"https://raw.githubusercontent.com/{repository}/{commit}/eve-interface/Package.appxmanifest", cancellationToken);
            return BuildOf(manifest);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException { InnerException: TimeoutException })
        {
            return null;
        }
    }

    // main's newest commits as GitHub's API lists them, read only when the panel opens and at most every ten minutes, well inside sixty unsigned calls an hour.
    public static async Task<string?> RecentCommitsAsync(string repository, CancellationToken cancellationToken)
    {
        try
        {
            return await GitHub.GetStringAsync($"https://api.github.com/repos/{repository}/commits?sha=main&per_page=30", cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    // The Identity element's Version, the build every part of eve names.
    public static string? BuildOf(string manifest)
        => System.Text.RegularExpressions.Regex.Match(manifest ?? string.Empty, "<Identity[^>]*\\sVersion=\"([0-9.]+)\"") is { Success: true } version ? version.Groups[1].Value : null;
}
