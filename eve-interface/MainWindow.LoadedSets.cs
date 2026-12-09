using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// Which benchmark sets are loaded into Data Explorer, read in one place and kept, and the one dropdown that offers them, on Questions, Question Sets
// and the evaluation editor alike: every set under its benchmark's heading, only a loaded one chosen.
public sealed partial class MainWindow
{
    // While a dropdown is being filled its choices change, and its page must not read again for each.
    private bool _fillingLoadedSets;

    // How many questions each set holds as last read, kept so a dropdown filled without waiting, such as the editor's, still offers only those with any.
    private IReadOnlyDictionary<string, int> _loadedSets = new Dictionary<string, int>(StringComparer.Ordinal);

    private async Task<IReadOnlyDictionary<string, int>> ReadLoadedSetsAsync()
    {
        if (_graphStore is not null)
            _loadedSets = KustoTable.Read(await _graphStore.QueryAsync(LongMemEvalPublication.LoadedQuery, CancellationToken.None).ConfigureAwait(true))
                .Select(row => (Id: row.Text("Flavor") ?? string.Empty, Count: (int)(row.Number("Questions") ?? 0))).Where(row => row.Id.Length > 0)
                .GroupBy(row => row.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Sum(row => row.Count), StringComparer.Ordinal);
        return _loadedSets;
    }

    // For the evaluation editor, which opens whether or not the sets can be read: it offers the ones it last knew, and Logs says why.
    private async Task ReadLoadedSetsForEditorAsync()
    {
        try
        {
            await ReadLoadedSetsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Warn("The loaded benchmark sets could not be read, so the editor offers the ones last read: " + DescribeReadFailure("Evaluation", ex));
        }
    }

    private static LongMemEvalFlavor? ChosenSet(ComboBox box)
        => (box.SelectedItem as ComboBoxItem)?.Tag is string id ? LongMemEvalPublication.Flavor(id) : null;

    // Every set under its benchmark's heading, one not loaded a ghost that cannot be chosen; an evaluation's own source is kept even as a ghost,
    // so an older evaluation still shows where it came from.
    private void FillLoadedSets(ComboBox box, IReadOnlyDictionary<string, int> loaded, string? noneChoice = null, string? choose = null)
    {
        string? chosen = choose ?? ChosenSet(box)?.Id;
        _fillingLoadedSets = true;
        try
        {
            box.Items.Clear();
            ComboBoxItem? first = null;
            ComboBoxItem? kept = null;
            if (noneChoice is not null)
            {
                first = new ComboBoxItem { Content = noneChoice, FontSize = StyleSizes.Body, MinHeight = 0, Padding = new Thickness(12, 2, 12, 2) };
                box.Items.Add(first);
            }
            bool underHeading = false;
            foreach (var choice in QuestionList.Choices(LongMemEvalPublication.Flavors, loaded))
            {
                if (choice.IsHeading)
                {
                    underHeading = true;
                    box.Items.Add(new ComboBoxItem { Content = choice.Text, IsEnabled = false, FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Padding = new Thickness(12, 4, 12, 1), MinHeight = 0 });
                    continue;
                }
                if (LongMemEvalPublication.Flavors.Count(flavor => flavor.Benchmark == LongMemEvalPublication.Flavor(choice.FlavorId!).Benchmark) == 1)
                    underHeading = false;
                var item = new ComboBoxItem
                {
                    Content = choice.Label,
                    Tag = choice.FlavorId,
                    IsEnabled = choice.Loaded,
                    Opacity = choice.Loaded ? 1 : 0.45,
                    FontSize = StyleSizes.Body,
                    MinHeight = 0,
                    Padding = new Thickness(underHeading ? 24 : 12, 2, 12, 2)
                };
                box.Items.Add(item);
                if (choice.FlavorId == chosen && choose is not null)
                    kept = item;
                if (!choice.Loaded)
                    continue;
                first ??= item;
                if (choice.FlavorId == chosen)
                    kept = item;
            }
            box.SelectedItem = kept ?? (noneChoice is not null && choose is null && chosen is null ? box.Items[0] : first);
        }
        finally
        {
            _fillingLoadedSets = false;
        }
    }
}
