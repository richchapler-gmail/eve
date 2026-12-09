using maas.Data;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// A grid given its columns as one string, controls:TableColumns.Widths="190,80,*", so a table's heading and each of its rows are laid out from
// the same written widths, kept once as a resource, and never drift apart.
public static class TableColumns
{
    public static readonly DependencyProperty WidthsProperty = DependencyProperty.RegisterAttached(
        "Widths", typeof(string), typeof(TableColumns), new PropertyMetadata(string.Empty, (target, e) => Apply(target as Grid, e.NewValue as string)));

    public static string GetWidths(DependencyObject target) => (string)target.GetValue(WidthsProperty);

    public static void SetWidths(DependencyObject target, string value) => target.SetValue(WidthsProperty, value);

    // The line between two columns, the table row's own white smoke, so headings and rows share one grid.
    private const string ColumnLineTag = "TableColumns.Line";

    private static void Apply(Grid? grid, string? widths)
    {
        if (grid is null)
            return;
        foreach (var line in grid.Children.OfType<Border>().Where(child => Equals(child.Tag, ColumnLineTag)).ToList())
            grid.Children.Remove(line);
        grid.ColumnDefinitions.Clear();
        foreach (var column in TableColumnWidths.Parse(widths))
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = column.Unit switch
                {
                    TableColumnUnit.Auto => GridLength.Auto,
                    TableColumnUnit.Star => new GridLength(column.Value, GridUnitType.Star),
                    _ => new GridLength(column.Value)
                }
            });
        for (int column = 0; column < grid.ColumnDefinitions.Count - 1; column++)
        {
            var line = new Border
            {
                Tag = ColumnLineTag,
                BorderBrush = Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue("RuleBrush", out object? rule) == true && rule is Microsoft.UI.Xaml.Media.Brush ruled ? ruled : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xE5, 0xE7, 0xEB)),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Margin = new Thickness(0, -2, 4, -2),
                IsHitTestVisible = false
            };
            Grid.SetColumn(line, column);
            Grid.SetRowSpan(line, 99);
            grid.Children.Insert(0, line);
        }
    }
}
