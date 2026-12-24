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

    // The required checks' runs on one commit, read once a pass only while the service is behind, so twenty-four calls an hour at most. Each is asked
    // for by name, since main's housekeeping workflows add runs to its newest commit until the ones that matter fall off a page of a hundred.
    public static async Task<string?> CheckRunsAsync(string repository, string commit, CancellationToken cancellationToken)
    {
        try
        {
            var answers = new List<string>();
            foreach (string name in RequiredChecks)
                answers.Add(await GitHub.GetStringAsync($"https://api.github.com/repos/{repository}/commits/{commit}/check-runs?check_name={name}&per_page=100", cancellationToken));
            return JoinCheckRuns(answers);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // GitHub's answers, one a check, as the single answer Verdict reads.
    public static string JoinCheckRuns(IEnumerable<string> answers)
        => new System.Text.Json.Nodes.JsonObject
        {
            ["check_runs"] = new System.Text.Json.Nodes.JsonArray(answers
                .SelectMany(answer => System.Text.Json.Nodes.JsonNode.Parse(answer)?["check_runs"] as System.Text.Json.Nodes.JsonArray ?? [])
                .Select(run => run?.DeepClone()).ToArray())
        }.ToJsonString();

    // The checks a commit of main must pass before any device runs it: its build and test, and its deploy, which is what went live.
    public static readonly string[] RequiredChecks = ["build-and-test", "deploy-eve"];

    // Passed only when the newest run of every required check succeeded; failed when one finished otherwise; waiting while any is missing or running,
    // a rerun included, since only the newest run of a check is its verdict.
    public static MainVerdict Verdict(string? checkRuns)
    {
        System.Text.Json.Nodes.JsonArray? runs;
        try { runs = System.Text.Json.Nodes.JsonNode.Parse(checkRuns ?? string.Empty)?["check_runs"] as System.Text.Json.Nodes.JsonArray; }
        catch (System.Text.Json.JsonException) { return MainVerdict.Waiting; }
        if (runs is null)
            return MainVerdict.Waiting;
        bool allPassed = true;
        foreach (string name in RequiredChecks)
        {
            var newest = runs.OfType<System.Text.Json.Nodes.JsonObject>()
                .Where(run => run["name"]?.GetValue<string>() == name)
                .OrderByDescending(run => run["id"]?.GetValue<long>() ?? 0)
                .FirstOrDefault();
            if (newest is null || newest["status"]?.GetValue<string>() != "completed")
                allPassed = false;
            else if (newest["conclusion"]?.GetValue<string>() != "success")
                return MainVerdict.Failed;
        }
        return allPassed ? MainVerdict.Passed : MainVerdict.Waiting;
    }

    // The Identity element's Version, the build every part of eve names.
    public static string? BuildOf(string manifest)
        => System.Text.RegularExpressions.Regex.Match(manifest ?? string.Empty, "<Identity[^>]*\\sVersion=\"([0-9.]+)\"") is { Success: true } version ? version.Groups[1].Value : null;
}

public enum MainVerdict
{
    Waiting,
    Passed,
    Failed,
}
