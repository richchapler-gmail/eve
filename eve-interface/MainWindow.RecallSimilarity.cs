using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using Microsoft.UI.Xaml;

namespace eve;

// Enrich's Settings page: the live similarity threshold, packed-turn cap, turns before, Eve weight, rarity bar and pack deviations, and Save.
// The rules are in eve.Data.RecallSimilarity, RecallPackedTurns, RecallEveWeight, RecallPrecedingTurns and RecallRankSetting.
public sealed partial class MainWindow
{
    private RecallSimilarity.Version? _recallSimilarity;
    private RecallPackedTurns.Version? _recallPackedTurns;
    private RecallEveWeight.Version? _recallEveWeight;
    private RecallPrecedingTurns.Version? _recallPrecedingTurns;
    private RecallRankSetting.Version? _recallRarityBar;
    private RecallRankSetting.Version? _recallPackDeviations;
    private RecallRankSetting.Version? _recallPackedChunks;

    // The reason every save from this page writes, since the page asks for none.
    private const string SavedOnEnrichSettings = "saved on Enrich, Settings";

    private async void EnrichSettingsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.EnrichSettings),
            () => RunFooterActivityAsync("Enrich", "Reading the packing settings", () => LoadRecallSimilarityAsync()));
    }

    private async Task LoadRecallSimilarityAsync(CancellationToken cancellationToken = default)
    {
        string? waitLine = DataExplorerWaitLine("Enrich", _graphStore is not null, () => LoadRecallSimilarityAsync(),
                "Data Explorer is not configured, so the live threshold cannot be read.");
        if (waitLine is not null || _graphStore is null)
        {
            RecallStatusTextBlock.Text = waitLine ?? string.Empty;
            return;
        }

        try
        {
            string body = await _graphStore.QueryAsync(RecallSimilarity.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallSimilarity = RecallSimilarity.Read(KustoTable.Read(body));
            string capBody = await _graphStore.QueryAsync(RecallPackedTurns.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallPackedTurns = RecallPackedTurns.Read(KustoTable.Read(capBody));
            string weightBody = await _graphStore.QueryAsync(RecallEveWeight.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallEveWeight = RecallEveWeight.Read(KustoTable.Read(weightBody));
            string beforeBody = await _graphStore.QueryAsync(RecallPrecedingTurns.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallPrecedingTurns = RecallPrecedingTurns.Read(KustoTable.Read(beforeBody));
            string rarityBody = await _graphStore.QueryAsync(RecallRankSetting.RarityBar.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallRarityBar = RecallRankSetting.RarityBar.Read(KustoTable.Read(rarityBody));
            string deviationsBody = await _graphStore.QueryAsync(RecallRankSetting.PackDeviations.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallPackDeviations = RecallRankSetting.PackDeviations.Read(KustoTable.Read(deviationsBody));
            string chunksBody = await _graphStore.QueryAsync(RecallRankSetting.PackedChunks.LiveQuery, cancellationToken).ConfigureAwait(true);
            _recallPackedChunks = RecallRankSetting.PackedChunks.Read(KustoTable.Read(chunksBody));
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Enrich", exception, () => LoadRecallSimilarityAsync());
            RecallStatusTextBlock.Text = reason is null ? string.Empty : $"The live threshold could not be read: {reason}";
            if (reason is not null)
                ReportFooterActivityFailure($"The live {RecallSimilarity.HeuristicId} threshold could not be read: {reason}");
            return;
        }

        RecallPackedTurnsSlider.Text = (_recallPackedTurns?.Cap ?? RecallPackedTurns.Default).ToString(CultureInfo.InvariantCulture);

        RecallPrecedingTurnsSlider.Text = (_recallPrecedingTurns?.Count ?? RecallPrecedingTurns.Default).ToString(CultureInfo.InvariantCulture);

        RecallEveWeightSlider.Text = (_recallEveWeight?.Weight ?? RecallEveWeight.Default).ToString("0.####", CultureInfo.InvariantCulture);

        RecallRarityBarSlider.Text = (_recallRarityBar?.Value ?? RecallRankSetting.RarityBar.Default).ToString("0.####", CultureInfo.InvariantCulture);

        RecallPackDeviationsSlider.Text = (_recallPackDeviations?.Value ?? RecallRankSetting.PackDeviations.Default).ToString("0.####", CultureInfo.InvariantCulture);

        RecallPackedChunksSlider.Text = (_recallPackedChunks?.Value ?? RecallRankSetting.PackedChunks.Default).ToString("0", CultureInfo.InvariantCulture);

        RecallThresholdSlider.Text = (_recallSimilarity?.Threshold ?? RecallSimilarity.Default).ToString("0.####", CultureInfo.InvariantCulture);

        RecallHistoryTextBlock.Text = RecallSettingHistory.Line(
        [
            new("similarity threshold", _recallSimilarity?.Timestamp, _recallSimilarity?.Source ?? string.Empty),
            new("most transcripts packed", _recallPackedTurns?.Timestamp, _recallPackedTurns?.Source ?? string.Empty),
            new("turns before each", _recallPrecedingTurns?.Timestamp, _recallPrecedingTurns?.Source ?? string.Empty),
            new("the assistant's weight", _recallEveWeight?.Timestamp, _recallEveWeight?.Source ?? string.Empty),
            new("rarity bar", _recallRarityBar?.Timestamp, _recallRarityBar?.Source ?? string.Empty),
            new("pack deviations", _recallPackDeviations?.Timestamp, _recallPackDeviations?.Source ?? string.Empty),
            new("most chunks packed", _recallPackedChunks?.Timestamp, _recallPackedChunks?.Source ?? string.Empty),
        ], at => DisplayClock.Format(at, "yyyy-MM-dd HH:mm"));
    }

    private async void RecallSave_Click(object sender, RoutedEventArgs e)
    {
        if (_graphStore is null)
        {
            RecallStatusTextBlock.Text = "Data Explorer is not configured, so nothing can be appended.";
            return;
        }

        // Each value is saved only when it differs from what is live; the table still keeps each save as a row, under one fixed reason.
        bool capChanged = !RecallPackedTurns.IsUnchanged(RecallPackedTurnsSlider.Text, _recallPackedTurns);
        bool weightChanged = !RecallEveWeight.IsUnchanged(RecallEveWeightSlider.Text, _recallEveWeight);
        bool beforeChanged = !RecallPrecedingTurns.IsUnchanged(RecallPrecedingTurnsSlider.Text, _recallPrecedingTurns);
        bool rarityChanged = !RecallRankSetting.RarityBar.IsUnchanged(RecallRarityBarSlider.Text, _recallRarityBar);
        bool deviationsChanged = !RecallRankSetting.PackDeviations.IsUnchanged(RecallPackDeviationsSlider.Text, _recallPackDeviations);
        bool chunksChanged = !RecallRankSetting.PackedChunks.IsUnchanged(RecallPackedChunksSlider.Text, _recallPackedChunks);
        bool thresholdChanged = !(double.TryParse(RecallThresholdSlider.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double typedThreshold)
            && Math.Abs((_recallSimilarity?.Threshold ?? RecallSimilarity.Default) - typedThreshold) < 0.0001);

        double threshold = 0;
        int cap = 0;
        double weight = 0;
        int before = 0;
        double rarity = 0;
        double deviations = 0;
        double chunks = 0;
        string? problem = !thresholdChanged && !capChanged && !weightChanged && !beforeChanged && !rarityChanged && !deviationsChanged && !chunksChanged
            ? "Nothing was saved: every value is the one already live."
            : (thresholdChanged ? RecallSimilarity.Problem(RecallThresholdSlider.Text, SavedOnEnrichSettings, _recallSimilarity, out threshold) : null)
              ?? (capChanged ? RecallPackedTurns.Problem(RecallPackedTurnsSlider.Text, SavedOnEnrichSettings, out cap) : null)
              ?? (weightChanged ? RecallEveWeight.Problem(RecallEveWeightSlider.Text, SavedOnEnrichSettings, out weight) : null)
              ?? (beforeChanged ? RecallPrecedingTurns.Problem(RecallPrecedingTurnsSlider.Text, SavedOnEnrichSettings, out before) : null)
              ?? (rarityChanged ? RecallRankSetting.RarityBar.Problem(RecallRarityBarSlider.Text, SavedOnEnrichSettings, out rarity) : null)
              ?? (deviationsChanged ? RecallRankSetting.PackDeviations.Problem(RecallPackDeviationsSlider.Text, SavedOnEnrichSettings, out deviations) : null)
              ?? (chunksChanged ? RecallRankSetting.PackedChunks.Problem(RecallPackedChunksSlider.Text, SavedOnEnrichSettings, out chunks) : null);

        if (problem is not null)
        {
            RecallStatusTextBlock.Text = problem;
            return;
        }

        try
        {
            RecallStatusTextBlock.Text = "Appending…";
            if (thresholdChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallSimilarity.AppendCommand(threshold, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (capChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallPackedTurns.AppendCommand(cap, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (weightChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallEveWeight.AppendCommand(weight, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (beforeChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallPrecedingTurns.AppendCommand(before, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (rarityChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallRankSetting.RarityBar.AppendCommand(rarity, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (deviationsChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallRankSetting.PackDeviations.AppendCommand(deviations, SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);
            if (chunksChanged)
                await _graphStore.ExecuteCommandAsync(
                    RecallRankSetting.PackedChunks.AppendCommand(Math.Round(chunks), SavedOnEnrichSettings, DateTimeOffset.UtcNow),
                    CancellationToken.None).ConfigureAwait(true);

            // Re-read so the pane shows what the table now answers with, not what was typed.
            await LoadRecallSimilarityAsync().ConfigureAwait(true);
            RecallStatusTextBlock.Text = "Saved. The next turn on every channel packs with it.";
        }
        catch (Exception exception)
        {
            RecallStatusTextBlock.Text = $"The recall settings could not be saved: {DescribeReadFailure("Configure", exception)}";
        }
    }
}
