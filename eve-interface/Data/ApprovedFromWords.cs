using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// A turn of the owner's as it was recorded: when, what he said, and what eve had said just before, without which a bare "yes" means nothing.
public sealed record RecordedTurn(string Id, DateTimeOffset At, string Prompt, string Before);

// What the owner said that asked for a change, as its question quotes it, and the turn found to hold it.
public sealed record SaidByTheOwner(string Words, RecordedTurn Turn);

// A finished change that goes live on what the owner already asked for, with no press: which question may, what stays his whatever anybody wrote, and the row
// that says so. Everything here is a plain test and no model's word. decision-what-he-asked-for-goes-live-without-a-press
public static class ApprovedFromWords
{
    // An older ask is as likely overtaken as still meant, so it is put to him.
    public static readonly TimeSpan Oldest = TimeSpan.FromDays(30);
    // Shorter than this names nothing that could be held against a change.
    public const int FewestLetters = 12;

    private static readonly Regex Quoted = new("^[ \\t*-]*Asked for: *(?<line>[\"“][^\\r\\n]+[\"”])", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> Asked(QueueItem item) => Quoted.Matches(item.Description).SelectMany(found => Quotations(found.Groups["line"].Value)).Distinct(StringComparer.Ordinal).ToList();

    // Each quotation on the line, one inside another left in it. Marks that don't pair leave the line as one, which is found in nothing he said and so waits for him.
    private static IReadOnlyList<string> Quotations(string line)
    {
        var quotations = new List<string>();
        int depth = 0, start = 0;
        for (int at = 0; at < line.Length; at++)
        {
            if (line[at] is not ('"' or '“' or '”'))
                continue;
            bool opens = line[at] == '“' || line[at] == '"' && (at == 0 || char.IsWhiteSpace(line[at - 1]) || line[at - 1] == '(');
            if (opens && depth++ == 0)
                start = at + 1;
            if (!opens && --depth == 0)
                quotations.Add(line[start..at].Trim());
            if (depth < 0)
                break;
        }
        return depth == 0 ? quotations : [line[1..^1].Trim()];
    }

    // The questions that name one pull request in the words he is shown and quote what he said that asked for it; any other waits for his press as before.
    public static IReadOnlyList<(QueueItem Item, int Pull)> Candidates(IReadOnlyList<QueueItem> latest)
        => latest.Where(item => QueueTable.Approvals([item], item.Owner).Count == 1 && Asked(item).Count > 0)
            .Select(item => (Item: item, Pulls: ApprovedChanges.Named(QueueTable.Words(item)))).Where(each => each.Pulls.Count == 1).Select(each => (each.Item, each.Pulls[0])).ToList();

    // His own turns that may hold the words, newest first, each with what eve had said before it. The longest run with no quotation mark or odd space in it finds
    // them, since those are what a copy changes.
    public static string TurnsQuery(string person, string words)
        => $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(person))} and Timestamp > ago({(int)Oldest.TotalDays}d) and isnotempty(Prompt)\n"
            + "| summarize arg_min(Timestamp, Prompt, Response) by ExchangeId | order by Timestamp asc | extend Before = prev(Response)\n"
            + $"| where Prompt contains {KustoText.Quote(Regex.Split(words, "[\"“”'‘’]|\\s{2,}").Select(part => part.Trim()).MaxBy(part => part.Length)!)} | top 10 by Timestamp desc | project ExchangeId, Timestamp, Prompt, Before";

    // The newest turn he said it in, letter for letter, only case, spacing and the kind of quotation mark apart; null when he said it in none.
    public static RecordedTurn? Turn(IReadOnlyList<KustoRow> rows, string words)
        => Letters(words) is var said && said.Count(char.IsLetter) < FewestLetters ? null
            : rows.Where(row => row.Time("Timestamp") is not null && Letters(row.Text("Prompt") ?? "").Contains(said, StringComparison.Ordinal))
                .Select(row => new RecordedTurn(row.Text("ExchangeId") ?? "", row.Time("Timestamp")!.Value, row.Text("Prompt") ?? "", row.Text("Before") ?? "")).MaxBy(turn => turn.At);

    private static string Letters(string text)
        => Regex.Replace(text.Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\''), @"\s+", " ").Trim().ToLowerInvariant();

    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    // Who may do what and how changes go live, by where they are kept.
    private static readonly Regex HisPlaces = new(@"^(CLAUDE\.md$|\.github/|\.claude/skills/(security-manager|approve-from-words)/|tools/(put-approved-live|level-branches|join-branches|mark-ready|finish-change|open-proposed|(?!hearth/).*\.ps1$))", Plain);
    private static readonly Regex HisNames = new("(Access|Admin|Authori[sz]|Purge|Secret|Credential|Sign-?In|Signed-?In|Password|Token|KeyCache|Key-?Vault|AskingUser|AgentNames|OwnerPress|ProposedChange|PoolWorker|Add-?User|EveUsers|ListUsers|Waiting-?Ask|Approv|Role|Identity|Permission|Trust|Grant|Network|Firewall|Polic(y|ies)|Set-?Instruction)", Plain);
    private static readonly Regex HisLines = new(@"roleAssignment|roleDefinition|principalId|AppRole|\.drop\b|\.purge\b|HttpMethod\.Delete|DeleteAsync|--delete\b", Plain);
    // A way in from outside, wherever it is written: who may use it is a line of its own that no name gives away.
    private static readonly Regex Doors = new(@"\[Function\(|HttpTrigger|AuthorizationLevel|\bMap(Get|Post|Put|Delete)\b", RegexOptions.CultureInvariant);
    // The files that hold his press and this rule among much else: only a line about either is his.
    private static readonly Regex HoldsTheRule = new(@"(QueueTable|QueueItems|RunWaitingJobs|Program)\.cs$", RegexOptions.CultureInvariant);
    private static readonly Regex RuleLines = new("Approv|Pressed|OwnerPress", RegexOptions.CultureInvariant);

    // What runs on Hearth or builds it. A change here goes live without his press only after a clean security reading of the same commit.
    private static readonly Regex OnHearth = new("^(eve-service|tools/hearth)/", Plain);
    // There, the files that hold a lock, the backup, the door eve asks through, the stop, or what gets installed.
    private static readonly Regex HisNamesOnHearth = new("(ClosedFolder|DeviceKey|DeviceJobs|HearthStop|TakeHearthWork|UpdateSelf|UpdateDesktop|InstalledFiles|GitHubMain|PersonRows|RunDeploy|Backup|autounattend|deploy-hearth)", Plain);
    // And, in any file there, a line that deletes or writes over, changes a right, a protection or a proof, reaches out or listens, or looks in his own synced folders.
    private static readonly Regex HisLinesOnHearth = new(@"Delete|overwrite|Remove-|Clear-|Disable-|\b(rm|rmdir|del|erase)\b|icacls|takeown|Set-Acl|AccessControl|AccessRule|LocalUser|LocalGroup|\bnet1? (user|localgroup|share)|SmbShare|RunAs|Firewall|netsh|Listener|"
        + @"(New|Set|Stop)-Service|\bsc(\.exe)? |Defender|MpPreference|BitLocker|manage-bde|ExecutionPolicy|RegistryKey|\breg(\.exe)? |ItemProperty|HK(LM|CU)|schtasks|ScheduledTask|iCloud|OneDrive|Google ?Drive|UserProfile|SpecialFolder\."
        + @"|https?://|HttpClient|WebRequest|Invoke-(Web|Rest)|Socket|Process\.Start|Start-Process|Certificate|Verif|Signature|\bRSA|\bskip", Plain);

    public static bool TouchesHearth(IReadOnlyList<(string Path, string Changes)> files) => files.Any(file => OnHearth.IsMatch(file.Path));

    // What the rebuild is made of, which GitHub tries on a Windows machine it throws away; no test copy runs it.
    public static bool TouchesHearthsRebuild(IReadOnlyList<(string Path, string Changes)> files) => files.Any(file => file.Path.StartsWith("tools/hearth/", StringComparison.OrdinalIgnoreCase));

    // Why this change waits for his own press whatever he said, or nothing when it need not. Each file as GitHub gives its difference.
    public static string StaysHis(IReadOnlyList<(string Path, string Changes)> files)
    {
        foreach (var (path, changes) in files)
        {
            if (path.StartsWith("eve-tests/", StringComparison.Ordinal) || path.StartsWith("eve-documentation/", StringComparison.Ordinal))
                continue;
            string name = path[(path.LastIndexOf('/') + 1)..];
            var lines = changes.Split('\n');
            bool Marked(string mark) => lines.TakeWhile(line => !line.StartsWith("@@", StringComparison.Ordinal)).Any(line => line.StartsWith(mark, StringComparison.Ordinal));
            var changed = lines.SkipWhile(line => !line.StartsWith("@@", StringComparison.Ordinal)).Where(line => line.StartsWith('+') || line.StartsWith('-')).ToList();
            // A name git puts in quotation marks, and a file it calls binary, are not read here, so neither is passed.
            if (path.StartsWith("diff --git", StringComparison.Ordinal) || lines.Any(line => line.StartsWith("Binary files", StringComparison.Ordinal) || line.StartsWith("GIT binary", StringComparison.Ordinal)))
                return "it holds a file that can't be read as text";
            if (HisPlaces.IsMatch(path) || HisNames.IsMatch(name))
                return $"it changes {name}, which decides who may do what or how things go live";
            if (Marked("deleted file") || Marked("rename from"))
                return $"it takes away {name}";
            if (Marked("new file") && name.EndsWith(".bicep", StringComparison.Ordinal) && !Regex.IsMatch(name, "^azure-api-management-(tool|schema)-", RegexOptions.CultureInvariant))
                return $"it adds {name}, a new thing in Azure that may cost money";
            if (changed.Any(line => line.StartsWith('-') && line.Contains("[Function(", StringComparison.Ordinal)))
                return $"it takes a function out of {name}";
            if (changed.Any(line => Doors.IsMatch(line)))
                return $"it adds or changes a way into eve, in {name}";
            if (changed.Any(line => HisLines.IsMatch(line)))
                return $"it touches a permission or a deletion in {name}";
            if (OnHearth.IsMatch(path) && HisNamesOnHearth.IsMatch(name))
                return $"it changes {name}, which guards Hearth or decides what is put on it";
            if (OnHearth.IsMatch(path) && changed.Any(line => HisLinesOnHearth.IsMatch(line)))
                return $"it touches a deletion, a protection or your own folders on Hearth, in {name}";
            if (HoldsTheRule.IsMatch(name) && changed.Any(line => RuleLines.IsMatch(line)))
                return $"it touches how a yes is given, in {name}";
        }
        // Work taken from one side and given to the other shows as both sides changing.
        return files.Any(file => Regex.IsMatch(file.Path, @"^eve-interface/(.*\.xaml(\.cs)?$|MainWindow)", RegexOptions.CultureInvariant)) && files.Any(file => file.Path.StartsWith("eve-functions/", StringComparison.Ordinal))
            ? "it changes both the desktop and Azure, so it may move work from one to the other" : "";
    }

    // The question answered by what he said, kept as his press is kept: the words of the question, at that moment, and beneath them his own.
    public static QueueItem Row(QueueItem item, IReadOnlyList<SaidByTheOwner> said, string commit, string why, DateTimeOffset now)
    {
        string record = Opening(item, now) + "\n" + string.Join("\n", said.Select(each => $"He said: \"{each.Words}\" Turn: {each.Turn.Id}"))
            + string.Create(CultureInfo.InvariantCulture, $"\nRead at {commit}. {why}");
        return item with
        {
            SavedAt = now, SavedBy = "eve", Status = "Done", WaitingOn = "", Progress = "Going live on what you asked for", Approved = true,
            Comment = item.Comment.Length > 0 ? record + "\n\n" + item.Comment : record,
        };
    }

    // The very row above, by the moment it was saved and the words it answers, so a later change to the item is not one.
    public static bool Is(QueueItem item)
        => item.Subject == QueueTable.ApprovalsSubject && item.Status == "Done" && QueueTable.IsPerson(item.Owner) && item.SavedBy == "eve"
            && item.Comment.StartsWith(Opening(item, item.SavedAt) + "\n", StringComparison.Ordinal);

    private static string Opening(QueueItem item, DateTimeOffset at)
        => $"{QueueTable.FromWordsPrefix}, {QueueTable.Moment(at)}, for these words and no others:\n{item.Title}\n{QueueTable.Words(item)}".TrimEnd();
}
