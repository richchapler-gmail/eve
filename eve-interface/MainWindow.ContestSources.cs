using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Import;
using Microsoft.UI.Xaml;

namespace maas;

// A source of contests on Benchmarks, under the benchmark it contests: downloaded into the benchmarks folder, imported as contests, purged as
// withdrawals, as a set is. eve-documentation/DECISIONS.md#decision-a-contest-sets-a-questionable-question-aside
public sealed partial class MainWindow
{
    private readonly ContestSourceItem _locomoAuditSource = new();

    private string LoCoMoAuditFolder() => Path.Combine(DownloadsFolder(), LoCoMoAudit.FolderName);

    private bool LoCoMoAuditDownloaded()
        => Enumerable.Range(0, LoCoMoAudit.SampleIds.Count).All(conversation => File.Exists(Path.Combine(LoCoMoAuditFolder(), LoCoMoAudit.FileName(conversation))));

    // Whether the files are in the folder, and how many of the audit's contests stand in the table.
    private async Task RefreshContestSourcesAsync()
    {
        var item = _locomoAuditSource;
        item.IsDownloaded = LoCoMoAuditDownloaded();
        if (_graphStore is null)
            return;
        try
        {
            await ReadQuestionStandingsAsync().ConfigureAwait(true);
            item.Standing = LoCoMoAudit.Standing(_questionsStandings);
        }
        catch (Exception ex)
        {
            item.Status = "Its contests could not be read: " + DescribeReadFailure("Benchmarks", ex);
        }
    }

    private Task DownloadContestSourceAsync()
        => RunContestSourceWorkAsync("Download", async () =>
        {
            string folder = LoCoMoAuditFolder();
            Directory.CreateDirectory(folder);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => _locomoAuditSource.Status = line), _log, "LoCoMo audit Download");
            for (int conversation = 0; conversation < LoCoMoAudit.SampleIds.Count; conversation++)
                await FetchFile.ToFileAsync(client, LoCoMoAudit.FileUrl(conversation), Path.Combine(folder, LoCoMoAudit.FileName(conversation)), null, log, CancellationToken.None).ConfigureAwait(true);
            return $"Downloaded the audit's ten files from commit {LoCoMoAudit.Commit[..7]}.";
        });

    // Every score-corrupting finding not yet contested filed in one command; one withdrawn by someone's own hand stays withdrawn.
    private Task ImportContestSourceAsync()
        => RunContestSourceWorkAsync("Import", async () =>
        {
            var findings = new List<LoCoMoAudit.Finding>();
            for (int conversation = 0; conversation < LoCoMoAudit.SampleIds.Count; conversation++)
                findings.AddRange(LoCoMoAudit.Read(conversation, await File.ReadAllTextAsync(Path.Combine(LoCoMoAuditFolder(), LoCoMoAudit.FileName(conversation))).ConfigureAwait(true)));
            await ReadQuestionStandingsAsync().ConfigureAwait(true);
            var toFile = LoCoMoAudit.ToFile(findings, _questionsStandings);
            if (toFile.Count > 0)
            {
                var at = DateTimeOffset.UtcNow;
                await _graphStore!.ExecuteCommandAsync(ContestedQuestionsTable.AppendCommand(toFile.Select(finding => new ContestStanding(
                    LoCoMoConversion.Benchmark, finding.QuestionId, true, LoCoMoAudit.ContestedBy, LoCoMoAudit.Because(finding), LoCoMoAudit.Reference, at))),
                    CancellationToken.None).ConfigureAwait(true);
            }
            return $"{LogDetail.Plural(toFile.Count, "question")} contested from the audit.";
        });

    // A withdrawal for each of the audit's contests still standing; nothing is deleted, since the table is appended to, and Import files them again.
    // What a purge of the audit does, asked once with whatever else is checked.
    private const string ContestSourcePurgeWarning = "Each question it contests comes back into every draw, by a withdrawal row of its own. Your own contests stay. Import files them again.";

    private async Task PurgeContestSourceAsync()
    {
        await RunContestSourceWorkAsync("Purge", async () =>
        {
            await ReadQuestionStandingsAsync().ConfigureAwait(true);
            var withdrawals = LoCoMoAudit.Withdrawals(_questionsStandings, SignedInAuthor(), DateTimeOffset.UtcNow);
            if (withdrawals.Count > 0)
                await _graphStore!.ExecuteCommandAsync(ContestedQuestionsTable.AppendCommand(withdrawals), CancellationToken.None).ConfigureAwait(true);
            return $"{LogDetail.Plural(withdrawals.Count, "contest")} withdrawn.";
        });
    }

    private async Task RunContestSourceWorkAsync(string action, Func<Task<string>> work)
    {
        var item = _locomoAuditSource;
        if (!item.IsIdle)
            return;
        if (action != "Download" && _graphStore is null)
        {
            item.Status = DataExplorerNotReady;
            return;
        }
        item.IsIdle = false;
        item.Status = $"{action}…";
        try
        {
            item.Status = await work().ConfigureAwait(true);
            _log.Info($"LoCoMo audit {action}: {item.Status}");
            if (action != "Download")
                await ReadContestedQuestionsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            item.Status = $"{action} failed: " + DescribeReadFailure("Benchmarks", ex);
        }
        finally
        {
            item.IsIdle = true;
        }
        await RefreshContestSourcesAsync().ConfigureAwait(true);
    }
}

// A contest source's card: what it is, its check box and its one badge, acted on from the Benchmarks bar as a set's card is.
public sealed class ContestSourceItem : Controls.ICheckableRow
{
    private bool _isChecked;
    private bool _isDownloaded;
    private bool _isIdle = true;
    private int _standing;
    private string _status = string.Empty;

    public string Name => "Contests: Penfield Labs audit";

    public string SourceFacts => $"99 of its 156 findings set aside, the 57 citation-only kept · commit {LoCoMoAudit.Commit[..7]} · independent, not peer reviewed";

    public string Line => _status.Length > 0 ? _status : _standing > 0 ? $"{_standing} contested" : "not imported";

    public bool IsDownloaded { get => _isDownloaded; set => Set(ref _isDownloaded, value); }

    public bool IsIdle { get => _isIdle; set => Set(ref _isIdle, value); }

    public int Standing { get => _standing; set { Set(ref _standing, value); Changed(nameof(Line)); } }

    public string Status { get => _status; set { Set(ref _status, value); Changed(nameof(Line)); } }

    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    // The one badge hanging off the card's corner, as a set's and a lexicon's: the step under way, or how far it has got.
    private (Controls.BadgeState State, string Text) Badge => Controls.CheckedRows.SourceBadge(_isDownloaded, _standing > 0,
        _isIdle ? Controls.SourceStep.None : _status.StartsWith("Download", StringComparison.Ordinal) ? Controls.SourceStep.Download
            : _status.StartsWith("Purge", StringComparison.Ordinal) ? Controls.SourceStep.Purge : Controls.SourceStep.Import,
        string.Empty, false);

    public Controls.BadgeState BadgeState => Badge.State;

    public string BadgeText => Badge.Text;

    public bool IsBusy => !_isIdle;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        Changed(name!);
        Changed(nameof(BadgeState));
        Changed(nameof(BadgeText));
        Changed(nameof(IsBusy));
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
