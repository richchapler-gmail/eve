using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// A pull request as a reader needs it named: what it says of itself and the commit its files are read at.
public sealed record PullRequestRead(int Number, string Title, string Body, string Commit, bool Draft, int ChangedFiles);

// The public repository read with no key: a pull request, its changes, a file at a commit and the list of files. It can write nothing, and the two
// hosts it reaches are fixed here, so no words a model reads can send it elsewhere.
public sealed class ReadRepository
{
    private const string Api = "https://api.github.com/repos/";
    private const string Raw = "https://raw.githubusercontent.com/";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    // Waited out between tries when GitHub says it is too busy, short beside the tick a look has.
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    private static readonly Regex RepositoryName = new(@"^[A-Za-z0-9_-][A-Za-z0-9._-]*/[A-Za-z0-9_-][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex CommitName = new("^([0-9a-f]{40}|main)$", RegexOptions.CultureInvariant);
    private static readonly Regex FilePath = new(@"^[A-Za-z0-9._][A-Za-z0-9._ /-]*$", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly string _repository;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;

    public ReadRepository(HttpClient http, string? repository, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        _wait = wait ?? Task.Delay;
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _repository = repository is not null && RepositoryName.IsMatch(repository) ? repository : throw new InvalidOperationException("The clock named no repository, so there is none to read.");
    }

    public async Task<PullRequestRead> PullRequestAsync(int number, CancellationToken cancellationToken)
    {
        var pull = JsonNode.Parse(await GetAsync($"{Api}{_repository}/pulls/{number}", "application/vnd.github+json", cancellationToken).ConfigureAwait(false)) as JsonObject
            ?? throw new InvalidOperationException($"GitHub's answer for #{number} was not a pull request.");
        string commit = JsonKinds.StringOrNull(pull["head"]?["sha"]) ?? string.Empty;
        return new PullRequestRead(number, JsonKinds.StringOrNull(pull["title"]) ?? string.Empty, JsonKinds.StringOrNull(pull["body"]) ?? string.Empty, Commit(commit),
            JsonKinds.IsTruthy(pull["draft"]), JsonKinds.TryReadInteger(pull["changed_files"], out long files) ? (int)files : 0);
    }

    // When this commit first passed the check of that name, or null while it has not.
    public async Task<DateTimeOffset?> PassedAsync(string commit, string check, CancellationToken cancellationToken)
        => ((await JsonAsync($"commits/{Commit(commit)}/check-runs?check_name={Uri.EscapeDataString(check)}&filter=latest", cancellationToken).ConfigureAwait(false))?["check_runs"] as JsonArray ?? [])
            .Where(run => Text(run, "name") == check && Text(run, "conclusion") == "success")
            .Select(run => DateTimeOffset.TryParse(Text(run, "completed_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null).Min();

    // Each changed file with its changes, in GitHub's own order, so one can be given alone when they are too long together.
    public async Task<IReadOnlyList<(string Path, string Changes)>> ChangesAsync(int number, CancellationToken cancellationToken)
        => PerFile(await GetAsync($"{Api}{_repository}/pulls/{number}", "application/vnd.github.diff", cancellationToken).ConfigureAwait(false));

    // The raw host needs none of the API's sixty calls an hour, so the API gives a file only when that host stays too busy.
    public async Task<string> FileAsync(string path, string commit, CancellationToken cancellationToken)
    {
        if (!FilePath.IsMatch(path) || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException($"\"{path}\" is not a path in the repository.");
        string escaped = string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
        try
        {
            return await GetAsync($"{Raw}{_repository}/{Commit(commit)}/{escaped}", "*/*", cancellationToken).ConfigureAwait(false);
        }
        catch (GitHubBusyException)
        {
            return await GetAsync($"{Api}{_repository}/contents/{escaped}?ref={Commit(commit)}", "application/vnd.github.raw+json", cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<string>> FilesAsync(string commit, CancellationToken cancellationToken)
        => (JsonNode.Parse(await GetAsync($"{Api}{_repository}/git/trees/{Commit(commit)}?recursive=1", "application/vnd.github+json", cancellationToken).ConfigureAwait(false))?["tree"] as JsonArray ?? [])
            .Where(entry => JsonKinds.StringOrNull(entry?["type"]) == "blob").Select(entry => JsonKinds.StringOrNull(entry!["path"]) ?? string.Empty).ToList();

    // What went live last, a line each, newest first.
    public async Task<string> CommitsAsync(int count, CancellationToken cancellationToken)
        => string.Join("\n", (JsonNode.Parse(await GetAsync($"{Api}{_repository}/commits?sha=main&per_page={Math.Clamp(count, 1, 100)}", "application/vnd.github+json", cancellationToken).ConfigureAwait(false)) as JsonArray ?? [])
            .Select(entry => $"{JsonKinds.StringOrNull(entry?["commit"]?["committer"]?["date"])} {Short(JsonKinds.StringOrNull(entry?["sha"]) ?? "")} {(JsonKinds.StringOrNull(entry?["commit"]?["message"]) ?? "").Split('\n')[0]}"));

    // The runs of its workflows that failed last, a line each, newest first.
    public async Task<string> FailedRunsAsync(int count, CancellationToken cancellationToken)
        => string.Join("\n", (await JsonAsync($"actions/runs?status=failure&per_page={Math.Clamp(count, 1, 100)}", cancellationToken).ConfigureAwait(false))?["workflow_runs"] is JsonArray runs
            ? runs.Select(run => $"{Text(run, "created_at")} | {Text(run, "id")} | {Text(run, "name")} | {Text(run, "head_branch")} | {Short(Text(run, "head_sha"))} | {Text(run, "display_title")}") : []);

    // Each job's marks are a call of their own, and with no key GitHub allows 60 an hour, which the Security Manager's readings share.
    private const int FailedJobsRead = 5;

    // One run's jobs with the steps that failed, and for the first that failed what GitHub marked as the failure. A log needs a key, and this has none.
    public async Task<string> FailedRunAsync(long run, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        int failedJobs = 0;
        foreach (var job in (await JsonAsync($"actions/runs/{run}/jobs?per_page=50", cancellationToken).ConfigureAwait(false))?["jobs"] as JsonArray ?? [])
        {
            string conclusion = Text(job, "conclusion");
            var steps = (job?["steps"] as JsonArray ?? []).Where(step => Text(step, "conclusion") == "failure").Select(step => Text(step, "name"));
            lines.Add($"{Text(job, "name")}: {conclusion}, {Text(job, "started_at")} to {Text(job, "completed_at")}{(string.Join(", ", steps) is { Length: > 0 } failed ? $", failed at: {failed}" : "")}");
            if (conclusion != "failure" || !JsonKinds.TryReadInteger(job?["id"], out long id))
                continue;
            if (++failedJobs > FailedJobsRead)
            {
                lines.Add($"  what GitHub marked here was not read: only the first {FailedJobsRead} failed jobs are");
                continue;
            }
            lines.AddRange((await JsonAsync($"check-runs/{id}/annotations?per_page=50", cancellationToken).ConfigureAwait(false) as JsonArray ?? [])
                .Where(mark => Text(mark, "annotation_level") == "failure").Select(mark => $"  {Text(mark, "path")}:{Text(mark, "start_line")}: {JsonKinds.Truncate(Text(mark, "message"), 1_000)}"));
        }
        return string.Join("\n", lines);
    }

    private async Task<JsonNode?> JsonAsync(string what, CancellationToken cancellationToken)
        => JsonNode.Parse(await GetAsync($"{Api}{_repository}/{what}", "application/vnd.github+json", cancellationToken).ConfigureAwait(false));

    private static string Text(JsonNode? from, string name) => from?[name]?.ToString() ?? "";

    private static string Short(string commit) => commit[..Math.Min(8, commit.Length)];

    // A name git puts in quotation marks is not read as a path, so that file goes by its heading, as it does in what Hearth gathers.
    public static IReadOnlyList<(string Path, string Changes)> PerFile(string diff)
        => Regex.Split(diff.Replace("\r\n", "\n", StringComparison.Ordinal), "(?m)^(?=diff --git )").Where(part => part.StartsWith("diff --git ", StringComparison.Ordinal))
            .Select(part => (Regex.Match(part, @"\Adiff --git a/.+? b/(?<path>.+)$", RegexOptions.Multiline) is { Success: true } named ? named.Groups["path"].Value : part.Split('\n')[0], part)).ToList();

    private static string Commit(string commit) => CommitName.IsMatch(commit) ? commit : throw new ArgumentException($"\"{commit}\" is not a commit.");

    private static bool IsBusy(HttpStatusCode status)
        => status is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    // A busy answer is asked again after each of Waits; any other refusal is final at once, since asking again would change nothing.
    private async Task<string> GetAsync(string address, string accept, CancellationToken cancellationToken)
    {
        for (int tried = 0; ; tried++)
        {
            var (status, text) = await AskAsync(address, accept, cancellationToken).ConfigureAwait(false);
            if ((int)status is >= 200 and < 300)
                return text;
            // GitHub's busy page is a web page, which says nothing its number does not.
            string said = $"GitHub answered {(int)status}{(text.TrimStart().StartsWith('<') ? "" : $": {JsonKinds.Truncate(text, 200)}")}";
            if (!IsBusy(status))
                throw new InvalidOperationException(said);
            if (tried == Waits.Length)
                throw new GitHubBusyException($"{said}, asked {tried + 1} times");
            await _wait(Waits[tried], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<(HttpStatusCode Status, string Text)> AskAsync(string address, string accept, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("eve", null));
        request.Headers.Accept.ParseAdd(accept);
        try
        {
            using var response = await _http.SendAsync(request, stop.Token).ConfigureAwait(false);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(stop.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"GitHub did not answer within {Timeout.TotalSeconds:0} s.");
        }
    }
}

// GitHub still too busy after every try, told apart from a refusal so a file may be asked for at its other address.
public sealed class GitHubBusyException(string message) : InvalidOperationException(message);
