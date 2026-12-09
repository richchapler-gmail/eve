using System;
using maas.Deploy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas;

// The Manifest button opens deploy-manifest.json as it is on disk, so what the Deploy tab is built from can be read whole.
public sealed partial class MainWindow
{
    private async void DeployManifestButton_Click(object sender, RoutedEventArgs e)
    {
        string text;
        try
        {
            text = DeployManifest.RawText();
        }
        catch (Exception ex)
        {
            text = $"deploy-manifest.json could not be read: {ex.Message}";
        }

        // AcceptsReturn before Text, because a TextBox given its text while single-line keeps only the first line.
        var viewer = new TextBox
        {
            AcceptsReturn = true,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = StyleSizes.Body,
            Height = Math.Max(300, (Content as FrameworkElement)?.ActualHeight * 0.7 ?? 600),
            Width = Math.Max(500, (Content as FrameworkElement)?.ActualWidth * 0.7 ?? 900)
        };
        viewer.Text = text;
        ScrollViewer.SetHorizontalScrollBarVisibility(viewer, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(viewer, ScrollBarVisibility.Auto);

        var dialog = new ContentDialog
        {
            Title = "deploy-manifest.json",
            Content = viewer,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = (Content as FrameworkElement)?.XamlRoot
        };

        // A ContentDialog caps its width well below a manifest's lines unless told otherwise.
        dialog.Resources["ContentDialogMaxWidth"] = viewer.Width + 48;
        dialog.Resources["ContentDialogMaxHeight"] = viewer.Height + 160;

        await dialog.ShowAsync();
    }
}
