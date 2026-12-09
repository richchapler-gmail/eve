using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// The Benchmarks page under Data: a card per set at the top, and the selected set in detail below; only the sets write.
public sealed partial class MainWindow
{
    private async void LongMemEvalTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.LongMemEval);
                PrepareLongMemEvalSets();
                ShowSelectedBenchmark();
            },
            () => RefreshLongMemEvalSetsAsync());
    }

    private void BenchmarkSet_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        => SelectBenchmarkSet((sender as FrameworkElement)?.DataContext as LongMemEvalSetItem);

    // One card is chosen at a time, outlined, and the details below are bound to it, so they follow its steps as they come.
    private void SelectBenchmarkSet(LongMemEvalSetItem? chosen)
    {
        if (chosen is null)
            return;
        foreach (var item in _longMemEvalSets)
            item.IsSelected = ReferenceEquals(item, chosen);
        ShowSelectedBenchmark();
    }

    private void ShowSelectedBenchmark()
        => BenchmarkDetailsPanel.DataContext = _longMemEvalSets.FirstOrDefault(item => item.IsSelected) ?? _longMemEvalSets.FirstOrDefault();
}
