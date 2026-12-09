using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Azure.Identity;
using maas.Data;
using Xunit;
using maas.Deploy;

namespace maas.Tests;

// The made-up sentences against the live Analyze function, tagged apart because it needs Azure Data Explorer.
// It reads nothing of the owner's and calls no model, so it spends nothing. Run it with: dotnet test --filter
// Category=analyze
[Trait("Category", "analyze")]
public sealed class AnalyzeLiveTests
{
    // Taken from the environment rather than a deployment record, so the group can point at another
    // database without a rebuild, and skips rather than fails where there is none.
    private const string QueryUriVariable = "MAAS_DATA_EXPLORER_QUERY_URI";
    private const string DatabaseVariable = "MAAS_DATA_EXPLORER_DATABASE";

    // The summary is checked whole, because it is the one line the bubble, the transcript and the turn
    // record all show; the desktop composes it from the rows the function returns.
    [SkippableFact]
    public async Task EveryMadeUpSentenceComposesTheSummaryLineItShould()
    {
        var file = ReadCases();
        var store = Store();

        var wrong = new List<string>();

        foreach (var expected in file.Cases)
        {
            var analysis = await store.QueryAsync(expected.Prompt, file.SaidAt, file.TimeZone);
            string want = Wanted(expected, "summary");

            if (!string.Equals(analysis.Summary, want, StringComparison.Ordinal))
                wrong.Add($"{expected.Id}: expected \"{want}\" but the function gave \"{analysis.Summary}\"");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    // Each question is checked against the findings for that question rather than against the summary,
    // because the summary prints only the top finding and a question may be answered more than once.
    [SkippableFact]
    public async Task EveryQuestionACaseNamesIsAnsweredTheWayItShould()
    {
        var file = ReadCases();
        var store = Store();

        var wrong = new List<string>();

        foreach (var expected in file.Cases)
        {
            var analysis = await store.QueryAsync(expected.Prompt, file.SaidAt, file.TimeZone);

            foreach (var one in expected.Expected.Where(one => one.Question != "summary"))
            {
                var answers = analysis.All(one.Question);

                if (!answers.Contains(one.Finding, StringComparer.Ordinal))
                    wrong.Add($"{expected.Id}: \"{one.Question}\" should answer \"{one.Finding}\" but answered [{string.Join("; ", answers)}]");
            }
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    // Every row is its own query, so each must run by itself and answer only its own question.
    [SkippableFact]
    public async Task EveryRowQueryRunsOnItsOwnAndAnswersOnlyItsOwnQuestion()
    {
        var file = ReadCases();
        var store = Store();

        var wrong = new List<string>();

        foreach (var row in AnalyzeRowQuery.Rows)
        {
            var findings = await store.RowAsync(row.Question, file.Cases[0].Prompt, file.SaidAt, file.TimeZone);

            foreach (var finding in findings.Where(finding => finding.Question != row.Question))
                wrong.Add($"{row.Question}: answered \"{finding.Question}\" as well");

            if (findings.Any(finding => finding.Ordinal != AnalyzeMap.For(row.Question)!.Ordinal))
                wrong.Add($"{row.Question}: stamped an ordinal that is not the map's");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    // No row comes back without a how or a score: those two are what the Analyze table shows beside the
    // finding, and a blank one reads as the row having been guessed at.
    [SkippableFact]
    public async Task EveryRowComesBackRankedWithAHowAndAScore()
    {
        var file = ReadCases();
        var store = Store();

        var wrong = new List<string>();

        foreach (var expected in file.Cases)
        {
            var analysis = await store.QueryAsync(expected.Prompt, file.SaidAt, file.TimeZone);

            if (analysis.Findings.Any(finding => string.IsNullOrWhiteSpace(finding.How) || finding.Score <= 0))
                wrong.Add($"{expected.Id}: a finding came back with no how or no score");

            if (analysis.Findings.Any(finding => string.IsNullOrWhiteSpace(finding.Query)))
                wrong.Add($"{expected.Id}: a finding came back without the query that found it");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    private static string Wanted(AnalyzeCase expected, string question)
        => expected.Expected.First(one => one.Question == question).Finding;

    private static AnalyzeStore Store()
    {
        string? queryUri = Environment.GetEnvironmentVariable(QueryUriVariable);
        string? database = Environment.GetEnvironmentVariable(DatabaseVariable);

        Skip.If(
            string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(database),
            $"Set {QueryUriVariable} and {DatabaseVariable} to run the Analyze group against the live function.");

        // The signed-in developer, because a stale AZURE_CLIENT_SECRET would fail DefaultAzureCredential here;
        // the 13 s default process timeout is shorter than `az` takes on this machine.
        return new AnalyzeStore(queryUri!, database!,
            new AzureCliCredential(new AzureCliCredentialOptions { ProcessTimeout = TimeSpan.FromSeconds(120) }));
    }

    private static AnalyzeCaseFile ReadCases()
    {
        string path = Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-tests", "Analyze", "analyze-cases.json");
        Assert.True(File.Exists(path), $"The Analyze cases were not found at {path}.");

        var file = JsonSerializer.Deserialize<AnalyzeCaseFile>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        Assert.NotNull(file);
        Assert.NotEmpty(file!.Cases);
        return file;
    }

    private sealed record AnalyzeCaseFile(DateTimeOffset SaidAt, string TimeZone, IReadOnlyList<AnalyzeCase> Cases);

    private sealed record AnalyzeCase(string Id, string Prompt, IReadOnlyList<ExpectedFinding> Expected);

    private sealed record ExpectedFinding(string Question, string Finding);
}
