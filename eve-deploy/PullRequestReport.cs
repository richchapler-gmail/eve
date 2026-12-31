using System.Text.Json;
using maas.Data;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// The pull requests open on GitHub and each one's build and test, written to Logs as one row of Type test, so In Flight shows them though the
// function app holds no GitHub credential: decision-github-writes-its-open-pull-requests-to-logs
public static class PullRequestReport
{
    public sealed record OpenPullRequest(int Number, string Title, string Check);

    // The words In Flight searches Logs for, so the row and its reader agree on one term.
    public const string Subject = "Pull requests open";

    public static async Task<int> RunAsync(string listPath)
    {
        string line = Line(Read(File.ReadAllText(listPath)));
        Console.WriteLine(line);
        var credential = DeployAll.Credential(DeployAll.Required("AZURE_TENANT_ID"));
        var (context, _) = await DeployAll.ContextAsync(credential, DeployAll.Required("AZURE_TENANT_ID"), DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        await DeployAll.SendToLogsAsync(credential, context, [new LogEntry(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), "INFO", line, LogTypes.Test, Source: "github")]);
        // Beside the list, since GitHub is off the factory's clock and runs this after every build and deploy.
        await CheckClock.RunAsync(credential, context);
        return 0;
    }

    // The workflow's list, an array of number, title and check; a row it cannot read is left out rather than guessed.
    public static IReadOnlyList<OpenPullRequest> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        var open = new List<OpenPullRequest>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("number", out var number) && number.TryGetInt32(out int value))
                open.Add(new OpenPullRequest(value, Text(element, "title"), Text(element, "check")));
        }
        return open;
    }

    // One part per pull request, oldest first: its number and build and test before the colon, its title after, with the bar a part is split by
    // taken out of the title so the page reads the parts back as written.
    public static string Line(IEnumerable<OpenPullRequest> open)
    {
        var parts = open.OrderBy(pullRequest => pullRequest.Number)
            .Select(pullRequest => $"#{pullRequest.Number} {pullRequest.Check.Trim()}: {pullRequest.Title.Replace('|', '/').Trim()}").ToArray();
        return parts.Length == 0 ? $"{Subject}: none" : $"{Subject} | {string.Join(" | ", parts)}";
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}
