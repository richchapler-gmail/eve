using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;

namespace maas;

// The Exclusions page under Parse: the stop list fnParse reads, each word with who put it there and why, and the build's proposals beside it.
// The rules are in maas.Data.ExcludedWordsTable.
public sealed partial class MainWindow
{
    private IReadOnlyList<ExcludedWord> _excluded = [];
    private IReadOnlyList<ProposedExclusion> _foundExclusions = [];

    private async void ExclusionsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Exclusions),
            () => RunFooterActivityAsync("Exclusions", "Reading the exclusion list", () => RefreshExclusionsAsync()));
    }

    private async Task RefreshExclusionsAsync(CancellationToken cancellationToken = default)
    {
        string? waitLine = DataExplorerWaitLine("Exclusions", _graphStore is not null, () => RefreshExclusionsAsync(),
            "Data Explorer is not configured, so the exclusion list cannot be read.");
        if (waitLine is not null || _graphStore is null)
        {
            ExclusionsStatusTextBlock.Text = waitLine ?? string.Empty;
            ShowExclusions();
            return;
        }

        try
        {
            string body = await _graphStore.QueryAsync(ExcludedWordsTable.StandingQuery, cancellationToken).ConfigureAwait(true);
            _excluded = ExcludedWordsTable.Read(KustoTable.Read(body));
            string found = await _graphStore.QueryAsync(ExcludedWordsTable.NounAndDeterminerQuery, cancellationToken).ConfigureAwait(true);
            _foundExclusions = ExcludedWordsTable.ReadNounAndDeterminer(KustoTable.Read(found));
            ShowExclusions();
            ExclusionsStatusTextBlock.Text = _excluded.Count switch
            {
                0 => "Nothing is excluded yet.",
                1 => "1 word is excluded.",
                _ => $"{_excluded.Count:N0} words are excluded."
            };
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Exclusions", exception, () => RefreshExclusionsAsync());
            ExclusionsStatusTextBlock.Text = reason is null ? string.Empty : $"The exclusion list could not be read: {reason}";
        }
    }

    private void ShowExclusions()
    {
        ExclusionsItems.ItemsSource = _excluded.Select(word => new ExclusionView(word.Word, word.Because, word.By,
            word.At == DateTimeOffset.MinValue ? string.Empty : DisplayClock.Format(word.At, "yyyy-MM-dd HH:mm"), Excluded: true)).ToArray();
        ExcludedEmptyTextBlock.Visibility = _excluded.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var remaining = ExcludedWordsTable.Remaining(_excluded, _foundExclusions);
        ProposedExclusionsItems.ItemsSource = remaining
            .Select(proposal => new ExclusionView(proposal.Word, proposal.Because, string.Empty, string.Empty, Excluded: false)).ToArray();
        // Each heading carries its count, so how many are out and how many are left to judge reads at a glance.
        ExcludedHeadingTextBlock.Text = $"Excluded ({_excluded.Count:N0})";
        ProposedHeadingTextBlock.Text = $"Proposed from the lexicons ({remaining.Count:N0} of {ExcludedWordsTable.All(_foundExclusions).Count:N0})";
    }

    // A pill carries its word and which side it came from, so a drop knows whether it is an exclusion or a word brought back.
    private void ExclusionPill_DragStarting(UIElement sender, Microsoft.UI.Xaml.DragStartingEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is ExclusionView pill)
            args.Data.SetText((pill.Excluded ? "excluded:" : "proposed:") + pill.Word);
    }

    private void ExclusionDropArea_DragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
        => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;

    private async void ExcludedDropArea_Drop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (await DroppedPillAsync(e) is ("proposed", string word))
            await ExcludeProposedAsync(word);
    }

    private async void ProposedDropArea_Drop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (await DroppedPillAsync(e) is ("excluded", string word))
            await IncludeAsync(word);
    }

    private static async Task<(string From, string Word)?> DroppedPillAsync(Microsoft.UI.Xaml.DragEventArgs e)
    {
        if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            return null;
        string text = await e.DataView.GetTextAsync();
        int colon = text.IndexOf(':');
        return colon <= 0 ? null : (text[..colon], text[(colon + 1)..]);
    }

    private async void ProposedPill_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ExclusionView pill)
            await ExcludeProposedAsync(pill.Word);
    }

    private async void ExcludedPill_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ExclusionView pill)
            await IncludeAsync(pill.Word);
    }

    // One command for every row, so a batch of proposals lands at once; the list is read again after, so the page never decides what stands.
    private async Task WriteExclusionsAsync(IReadOnlyList<ExcludedWord> rows, string done)
    {
        if (_graphStore is null || rows.Count == 0)
            return;
        try
        {
            await _graphStore.ExecuteCommandAsync(ExcludedWordsTable.AppendCommand(rows), CancellationToken.None).ConfigureAwait(true);
            await RefreshExclusionsAsync();
            ExclusionsStatusTextBlock.Text = done;
        }
        catch (Exception exception)
        {
            string reason = DescribeReadFailure("Exclusions", exception, log: true);
            ExclusionsStatusTextBlock.Text = $"The exclusion list could not be written: {reason}";
        }
    }

    private ExcludedWord Row(string word, bool excluded, string because)
        => new(ExcludedWordsTable.Key(word), excluded, SignedInAuthor(), because, DateTimeOffset.UtcNow);

    private async void ExcludeTypedWordButton_Click(object sender, RoutedEventArgs e)
    {
        string word = ExcludedWordsTable.Key(ExclusionWordTextBox.Text);
        string because = ExclusionReasonTextBox.Text?.Trim() ?? string.Empty;
        if (word.Length == 0 || because.Length == 0)
        {
            ExclusionsStatusTextBlock.Text = "Type the word and why it is out, then Exclude.";
            return;
        }
        await WriteExclusionsAsync([Row(word, true, because)], $"Excluded \"{word}\".");
        ExclusionWordTextBox.Text = ExclusionReasonTextBox.Text = string.Empty;
    }

    private Task IncludeAsync(string word)
        => WriteExclusionsAsync([Row(word, false, "brought back")], $"Brought \"{word}\" back; the lexicons tag it again.");

    // A proposal keeps its own reason; a word dropped from elsewhere has none, so it says where it came from.
    private Task ExcludeProposedAsync(string word)
    {
        string because = ExcludedWordsTable.All(_foundExclusions).FirstOrDefault(proposal => proposal.Word == word)?.Because ?? "found on Exclusions";
        return WriteExclusionsAsync([Row(word, true, because)], $"Excluded \"{word}\".");
    }

    private async void ExcludeEveryProposedButton_Click(object sender, RoutedEventArgs e)
    {
        var rows = ExcludedWordsTable.Remaining(_excluded, _foundExclusions).Select(proposal => Row(proposal.Word, true, proposal.Because)).ToArray();
        await WriteExclusionsAsync(rows, $"Excluded {rows.Length:N0} proposed words.");
    }

    // From a row on Words, opportunistically, as the owner finds them; the reason says where it was found, and he can restate it on
    // Exclusions.
    private async void ExcludeWordFromWordsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string word } || _graphStore is null)
            return;
        try
        {
            await _graphStore.ExecuteCommandAsync(ExcludedWordsTable.AppendCommand([Row(word, true, "found on Words")]), CancellationToken.None).ConfigureAwait(true);
            SetFooterPageLine(AppTab.Words, $"Excluded \"{ExcludedWordsTable.Key(word)}\"; Exclusions lists it, and fnParse leaves it untagged from now on.");
        }
        catch (Exception exception)
        {
            string reason = DescribeReadFailure("Words", exception, log: true);
            SetFooterPageLine(AppTab.Words, $"\"{word}\" could not be excluded: {reason}");
        }
    }
}

// One pill of the exclusion list or the proposals; its tooltip says why, and for an excluded word who and when, and how to move it.
public sealed record ExclusionView(string Word, string Because, string By, string When, bool Excluded)
{
    public string Tip => Excluded
        ? $"{Because}{(By.Length > 0 ? $" · {By}" : string.Empty)}{(When.Length > 0 ? $" · {When}" : string.Empty)}. Press or drag back to Proposed to bring it back."
        : $"{Because}. Press or drag to Excluded to exclude it.";
}
