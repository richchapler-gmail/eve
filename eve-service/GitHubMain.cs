using System.Text.Json;

namespace maas.Service;

// main's newest commit and the build its manifest names, read from GitHub; null when GitHub cannot be read, so a job waits for the next pass.
public static class GitHubMain
{
    private static readonly HttpClient GitHub = new() { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "eve-service" } } };

    public static async Task<string?> CommitAsync(string repository, CancellationToken cancellationToken)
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

    // The Identity element's Version, the build every part of eve names.
    public static string? BuildOf(string manifest)
        => System.Text.RegularExpressions.Regex.Match(manifest ?? string.Empty, "<Identity[^>]*\\sVersion=\"([0-9.]+)\"") is { Success: true } version ? version.Groups[1].Value : null;
}
