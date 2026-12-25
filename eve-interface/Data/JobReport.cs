using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace maas.Data;

// How one run of a job went, read from the report it files in Logs: a bold first line of who, when and how it went, a few bullets for the owner, then
// the items it touched for the team. The email and the reports the clock's own jobs file both go through here.
public sealed partial record JobReport(string Id, DateTimeOffset At, string Job, string Outcome, string Headline, IReadOnlyList<string> Bullets)
{
    public const string Good = "Good", Mixed = "Mixed", Bad = "Bad";
    public const string Did = "Did", DidNotWork = "Didn't Work", Next = "Next", FromYou = "From You";
    public static readonly string[] Outcomes = [Good, Mixed, Bad];
    public static readonly string[] Headers = [Did, DidNotWork, Next, FromYou];
    public const int MostBullets = 4;

    [GeneratedRegex(@"\bq-[0-9a-f]{6,}\b")]
    private static partial Regex ItemId();

    [GeneratedRegex(@"^(nothing|no new)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpensWithNothing();

    [GeneratedRegex(@"^\*\*(?<header>[^*]+)\*\*:?\s*(?<sentence>.*)$", RegexOptions.Singleline)]
    private static partial Regex Bold();

    // One Logs row of type scheduled. An older report's first line names nobody, so its row's job does; one written as plain lines is told line by line.
    public static JobReport Read(string id, DateTimeOffset at, string job, string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).ToList();
        string first = lines.FirstOrDefault(line => line.Length > 0) ?? "";
        var parts = first.StartsWith("**", StringComparison.Ordinal) && first.EndsWith("**", StringComparison.Ordinal) ? first.Trim('*').Split('·', StringSplitOptions.TrimEntries) : [];
        string outcome = parts.Length > 2 ? Outcomes.FirstOrDefault(each => each.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)) ?? "" : "";
        string name = AgentNames.Current(outcome.Length > 0 ? parts[0] : job);

        // What is below the bullets is the team's, and any line that names an item is too, wherever it stands.
        var told = lines.SkipWhile(line => line != first).Skip(parts.Length > 0 ? 1 : 0).Where(line => line.Length > 0)
            .TakeWhile(line => !line.StartsWith("Items", StringComparison.Ordinal) && !ItemId().IsMatch(line)).ToList();
        var bullets = told.SkipWhile(line => !IsBullet(line)).TakeWhile(IsBullet).Select(line => line[2..].Trim()).ToList();
        return new JobReport(id, at, name.Length > 0 ? name : "A job", outcome, parts.Length > 0 ? string.Join(" · ", parts.Select(AgentNames.Current)) : "", bullets.Count > 0 ? bullets : told);
    }

    private static bool IsBullet(string line) => line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("- ", StringComparison.Ordinal);

    // One bullet, and what it says is that there was nothing to do; a report with more to say is always told.
    public bool IsNothing => Bullets.Count == 0
        || (Bullets.Count == 1 && Split(Bullets[0]) is var (header, sentence) && (OpensWithNothing().IsMatch(header) || OpensWithNothing().IsMatch(sentence)));

    // A report in the form the owner asked for, by a job that writes its own: who, when and how it went, then its bullets, then what only the team reads.
    public static string Write(string job, DateTime local, string outcome, IEnumerable<(string Header, string Sentence)> bullets, string forTheTeam)
        => $"**{job} · {local.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)} · {outcome}**\n\n"
            + string.Join("\n", bullets.Take(MostBullets).Select(bullet => $"* **{bullet.Header}**: {bullet.Sentence}"))
            + $"\n\nItems touched:\n{forTheTeam}";

    // One report is told by its job and how it went; several by how many and whose, the ones that went badly first, since a phone shows only the start.
    public static string Subject(IReadOnlyList<JobReport> reports)
        => reports.Count == 1 ? Named(reports[0])
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reports.Count} reports: {string.Join(", ", reports.OrderBy(report => report.Outcome switch { Bad => 0, Mixed => 1, _ => 2 }).Select(Named).Distinct())}");

    private static string Named(JobReport report) => report.Outcome.Length > 0 ? $"{report.Job}: {report.Outcome}" : report.Job;

    public static string PlainText(IReadOnlyList<JobReport> reports)
        => string.Join("\n\n", reports.Select(report => Title(report) + "\n" + string.Join("\n", report.Bullets.Select(bullet => Split(bullet) is var (header, sentence) && header.Length > 0 ? $"* {header}: {sentence}" : $"* {sentence}"))));

    // Every word a run wrote is encoded, so what it read somewhere can never become a link or a picture in the owner's mail.
    public static string Html(IReadOnlyList<JobReport> reports)
        => "<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:15px\">" + string.Concat(reports.Select(report => $"<p><b>{WebUtility.HtmlEncode(Title(report))}</b></p><ul>"
            + string.Concat(report.Bullets.Select(bullet => Split(bullet) is var (header, sentence) && header.Length > 0 ? $"<li><b>{WebUtility.HtmlEncode(header)}</b>: {WebUtility.HtmlEncode(sentence)}</li>" : $"<li>{WebUtility.HtmlEncode(sentence)}</li>")) + "</ul>")) + "</div>";

    // An older report's first line holds only the time, so its job stands before it.
    private static string Title(JobReport report) => report.Outcome.Length > 0 ? report.Headline : report.Headline.Length > 0 ? $"{report.Job} · {report.Headline}" : report.Job;

    private static (string Header, string Sentence) Split(string bullet)
        => Bold().Match(bullet) is { Success: true } match ? (match.Groups["header"].Value.Trim().TrimEnd(':'), Plain(match.Groups["sentence"].Value)) : ("", Plain(bullet));

    private static string Plain(string words) => words.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal).Trim();

    // The reports filed since one moment, oldest first.
    public static string Query(DateTimeOffset since)
        => $"{EveTables.Logs} | where Timestamp >= {KustoText.Time(since)} and Type == {KustoText.Quote(LogTypes.Scheduled)} "
            + "| project LogId, Timestamp, Activity, Message | order by Timestamp asc";

    public static IReadOnlyList<JobReport> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Time("Timestamp") is not null && !string.IsNullOrEmpty(row.Text("LogId")))
            .Select(row => Read(row.Text("LogId")!, row.Time("Timestamp")!.Value, row.Text("Activity") ?? "", row.Text("Message") ?? "")).ToList();
}
