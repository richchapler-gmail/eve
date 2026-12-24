using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private: one open pull request read from GitHub with no sign-in, since the repository is public and the function app holds no GitHub credential.
public static class ReadPullRequest
{
    private static readonly Regex RepositoryName = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // Null when it is closed or gone, so what waits on it is not read; any other refusal, GitHub's hourly limit among them, is thrown.
    public static async Task<ChangeToRead?> ReadAsync(HttpClient http, string repository, int number, Func<string, bool> wanted, CancellationToken cancellationToken)
    {
        if (!RepositoryName.IsMatch(repository))
            throw new InvalidOperationException("No repository was named, so no pull request can be read; the watch pipeline sends it.");
        string address = $"https://api.github.com/repos/{repository}/pulls/{number.ToString(CultureInfo.InvariantCulture)}";
        string? json = await GetAsync(http, address, "application/vnd.github+json", cancellationToken).ConfigureAwait(false);
        if (json is null || JsonNode.Parse(json) is not JsonObject pull || JsonKinds.StringOrNull(pull["state"]) != "open")
            return null;
        string head = JsonKinds.StringOrNull(pull["head"]?["sha"]) ?? throw new InvalidOperationException($"GitHub gave #{number} no head commit.");
        string difference = !wanted(head) ? string.Empty : await GetAsync(http, address, "application/vnd.github.diff", cancellationToken).ConfigureAwait(false) ?? string.Empty;
        return new ChangeToRead(head, JsonKinds.StringOrNull(pull["title"]) ?? string.Empty, JsonKinds.StringOrNull(pull["body"]) ?? string.Empty, difference);
    }

    private static async Task<string?> GetAsync(HttpClient http, string address, string accept, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse(accept));
        request.Headers.UserAgent.ParseAdd("eve");
        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GitHub answered {(int)response.StatusCode} for {address}.");
        return await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
    }
}
