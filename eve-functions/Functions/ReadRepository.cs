using System;
using System.Collections.Generic;
using System.Linq;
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
    private static readonly Regex RepositoryName = new(@"^[A-Za-z0-9_-][A-Za-z0-9._-]*/[A-Za-z0-9_-][A-Za-z0-9._-]*$", RegexOptions.CultureInvariant);
    private static readonly Regex CommitName = new("^([0-9a-f]{40}|main)$", RegexOptions.CultureInvariant);
    private static readonly Regex FilePath = new(@"^[A-Za-z0-9._][A-Za-z0-9._ /-]*$", RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly string _repository;

    public ReadRepository(HttpClient http, string? repository)
    {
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

    // Each changed file with its changes, in GitHub's own order, so one can be given alone when they are too long together.
    public async Task<IReadOnlyList<(string Path, string Changes)>> ChangesAsync(int number, CancellationToken cancellationToken)
        => PerFile(await GetAsync($"{Api}{_repository}/pulls/{number}", "application/vnd.github.diff", cancellationToken).ConfigureAwait(false));

    public Task<string> FileAsync(string path, string commit, CancellationToken cancellationToken)
    {
        if (!FilePath.IsMatch(path) || path.Split('/').Any(part => part is "" or "." or ".."))
            throw new ArgumentException($"\"{path}\" is not a path in the repository.");
        return GetAsync($"{Raw}{_repository}/{Commit(commit)}/{string.Join("/", path.Split('/').Select(Uri.EscapeDataString))}", "*/*", cancellationToken);
    }

    public async Task<IReadOnlyList<string>> FilesAsync(string commit, CancellationToken cancellationToken)
        => (JsonNode.Parse(await GetAsync($"{Api}{_repository}/git/trees/{Commit(commit)}?recursive=1", "application/vnd.github+json", cancellationToken).ConfigureAwait(false))?["tree"] as JsonArray ?? [])
            .Where(entry => JsonKinds.StringOrNull(entry?["type"]) == "blob").Select(entry => JsonKinds.StringOrNull(entry!["path"]) ?? string.Empty).ToList();

    // What went live last, a line each, newest first.
    public async Task<string> CommitsAsync(int count, CancellationToken cancellationToken)
        => string.Join("\n", (JsonNode.Parse(await GetAsync($"{Api}{_repository}/commits?sha=main&per_page={Math.Clamp(count, 1, 100)}", "application/vnd.github+json", cancellationToken).ConfigureAwait(false)) as JsonArray ?? [])
            .Select(entry => $"{JsonKinds.StringOrNull(entry?["commit"]?["committer"]?["date"])} {Short(JsonKinds.StringOrNull(entry?["sha"]) ?? "")} {(JsonKinds.StringOrNull(entry?["commit"]?["message"]) ?? "").Split('\n')[0]}"));

    private static string Short(string commit) => commit[..Math.Min(8, commit.Length)];

    // A name git puts in quotation marks is not read as a path, so that file goes by its heading, as it does in what Hearth gathers.
    public static IReadOnlyList<(string Path, string Changes)> PerFile(string diff)
        => Regex.Split(diff.Replace("\r\n", "\n", StringComparison.Ordinal), "(?m)^(?=diff --git )").Where(part => part.StartsWith("diff --git ", StringComparison.Ordinal))
            .Select(part => (Regex.Match(part, @"\Adiff --git a/.+? b/(?<path>.+)$", RegexOptions.Multiline) is { Success: true } named ? named.Groups["path"].Value : part.Split('\n')[0], part)).ToList();

    private static string Commit(string commit) => CommitName.IsMatch(commit) ? commit : throw new ArgumentException($"\"{commit}\" is not a commit.");

    private async Task<string> GetAsync(string address, string accept, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("eve", null));
        request.Headers.Accept.ParseAdd(accept);
        try
        {
            using var response = await _http.SendAsync(request, stop.Token).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(stop.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? text : throw new InvalidOperationException($"GitHub answered {(int)response.StatusCode}: {JsonKinds.Truncate(text, 200)}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"GitHub did not answer within {Timeout.TotalSeconds:0} s.");
        }
    }
}
