using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using eve.Purge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace eve;

// Governance page's Backfill: the chosen people's turns sent again through embed_turn, a few at a time, so their summaries are made under the current rules.
public sealed partial class MainWindow
{
    // Set while a backfill runs, so the same button stops it after the turns already sent.
    private CancellationTokenSource? _backfillStop;

    private async void BackfillSummaries_Click(object sender, RoutedEventArgs e)
    {
        if (_backfillStop is { } running)
        {
            running.Cancel();
            BackfillSummariesButton.IsEnabled = false;
            return;
        }
        var whose = ChosenPurgeWhose();
        if (whose == UnkeptTrialUsers)
        {
            PurgeDataStatusTextBlock.Text = "Backfill: choose people, not the trial users no evaluation keeps";
            return;
        }
        if (_transcriptStore is null || _transcribeClient is not { } client)
        {
            PurgeDataStatusTextBlock.Text = "Backfill: sign in first";
            return;
        }

        BackfillSummariesButton.IsEnabled = false;
        // The status bar says what is happening while it happens, reading then sending, since a read of everyone's turns takes a while.
        int activity = BeginFooterActivity("Backfill");
        try
        {
            PurgeDataStatusTextBlock.Text = "Backfill: reading turns";
            UpdateFooterActivity(activity, "Backfill reading turns");
            IReadOnlyCollection<string>? userIds = whose is { IsEveryone: false, Except: false, StartsWith: false } ? [whose.UserId!] : null;
            var turns = new List<TranscriptExchange>();
            for (int skip = 0; ; skip += TranscriptStore.MaxPageSize)
            {
                var page = await _transcriptStore.QueryTurnPageAsync(skip, TranscriptStore.MaxPageSize, CancellationToken.None, userIds: userIds).ConfigureAwait(true);
                turns.AddRange(page.Items);
                UpdateFooterActivity(activity, $"Backfill reading turns: {turns.Count:N0} read");
                if (!page.HasMore || page.Items.Count == 0)
                    break;
            }

            var missing = SummaryBackfill.Chosen(turns, whose, everyTurn: false);
            var every = SummaryBackfill.Chosen(turns, whose, everyTurn: true);
            var (everyTurn, howMany) = await ConfirmBackfillAsync(ChosenPurgeUsersText(), missing.Count, every.Count);
            if (everyTurn is null)
            {
                PurgeDataStatusTextBlock.Text = "Nothing was backfilled";
                CompleteFooterActivity(activity);
                return;
            }

            var chosen = (everyTurn == true ? every : missing).Take(howMany).ToArray();
            _backfillStop = new CancellationTokenSource();
            BackfillSummariesButton.Content = "Stop backfill";
            BackfillSummariesButton.IsEnabled = true;
            _log.Info($"Backfill started for {ChosenPurgeUsersText()}: {chosen.Length} turns");
            var clock = Stopwatch.StartNew();
            int sent = 0, failed = 0;
            foreach (var batch in chosen.Chunk(SummaryBackfill.TurnsAtOnce))
            {
                if (_backfillStop.IsCancellationRequested)
                    break;
                var outcomes = await Task.WhenAll(batch.Select(turn => client.RecordAsync(TurnRecord.SentAgain(turn.Timestamp, turn.ConversationId, turn.ExchangeId, turn.TurnId,
                    turn.Channel, turn.UserId, turn.UserDisplayName, turn.Prompt, turn.PackedPrompt, turn.Response, turn.Model, turn.AppVersion)))).ConfigureAwait(true);
                for (int index = 0; index < batch.Length; index++)
                {
                    if (outcomes[index].Recorded)
                        TranscriptRow.MarkSentToSummarize(batch[index].ExchangeId);
                    else
                    {
                        failed++;
                        _log.Error($"Backfill could not send turn {batch[index].TurnId}: {outcomes[index].Error}");
                    }
                }
                sent += batch.Length;
                PurgeDataStatusTextBlock.Text = SummaryBackfill.Status(sent, chosen.Length, failed, clock.Elapsed);
                UpdateFooterActivity(activity, PurgeDataStatusTextBlock.Text);
            }
            _log.Info($"Backfill sent {sent - failed} of {chosen.Length} turns, {failed} failed");
            PurgeDataStatusTextBlock.Text = $"Backfill {(_backfillStop.IsCancellationRequested ? "stopped" : "sent")} {sent - failed} of {chosen.Length}: {(failed > 0 ? $"{failed} failed, " : string.Empty)}summaries land over the next minutes, and Costs shows what they cost";
            CompleteFooterActivity(activity);
        }
        catch (Exception ex)
        {
            PurgeDataStatusTextBlock.Text = "Backfill failed: " + ex.Message;
            FailFooterActivity(activity, "Backfill failed: " + ex.Message);
            _log.Error("Backfill failed: " + ex.Message);
        }
        finally
        {
            _backfillStop?.Dispose();
            _backfillStop = null;
            GovernanceStepsChanged();
            BackfillSummariesButton.IsEnabled = true;
        }
    }

    // Null when cancelled; true to send every turn again, false for only the turns never restated; and how many to send, oldest first, a few by default
    // so the cost of a few is seen before the rest.
    private async Task<(bool? EveryTurn, int HowMany)> ConfirmBackfillAsync(string whose, int missing, int every)
    {
        if (Content is not FrameworkElement { XamlRoot: not null } root)
            return (null, 0);
        var everyBox = new CheckBox { Content = $"Also summarize again the {every - missing:N0} turns summarized under older rules", IsEnabled = every > missing };
        var howMany = new NumberBox
        {
            Header = "How many turns, oldest first",
            Minimum = 1,
            Maximum = Math.Max(1, every),
            Value = Math.Min(SummaryBackfill.FirstBatch, Math.Max(1, missing)),
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
        };
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap };
        void Describe()
        {
            int available = everyBox.IsChecked == true ? every : missing;
            int turns = Math.Min(available, double.IsNaN(howMany.Value) ? 0 : (int)howMany.Value);
            line.Text = $"{SummaryBackfill.Estimate(turns)} of {available:N0} for {whose}. You can stop it at any time with the same button.";
        }
        everyBox.Click += (_, _) => Describe();
        howMany.ValueChanged += (_, _) => Describe();
        Describe();
        var body = new StackPanel { Spacing = 8, Children = { howMany, everyBox, line } };
        var dialog = new ContentDialog
        {
            Title = "Backfill summaries?",
            Content = body,
            PrimaryButtonText = "Backfill",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = every > 0,
            XamlRoot = root.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return (null, 0);
        return (everyBox.IsChecked == true, double.IsNaN(howMany.Value) ? 0 : (int)howMany.Value);
    }
}
