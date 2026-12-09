using System;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// The app's one status popup: any part of the app shows a line under its own key and ends it when done, and the popup opens, redraws and closes around them.
// Built in code so no page carries XAML for it; what it holds and when it may close are StatusPopupLines.
public sealed class StatusPopup(Func<XamlRoot?> root, Action<string> logFailure)
{
    private readonly StatusPopupLines _lines = new();
    private ContentDialog? _dialog;
    private StackPanel? _body;

    // A wait shows a turning ring and holds the popup open unless canHide; a result shows no ring and may be closed.
    public void Show(string key, string title, string text, bool isWaiting, bool canHide = false)
    {
        _lines.Show(key, title, text, isWaiting, canHide);
        Redraw();
    }

    public bool Has(string key) => _lines.Has(key);

    public void End(string key)
    {
        if (!_lines.Has(key))
            return;
        _lines.End(key);
        Redraw();
    }

    private void Redraw()
    {
        if (!_lines.IsShown)
        {
            if (_dialog is { } shown)
            {
                _dialog = null;
                shown.Hide();
            }
            return;
        }

        if (_dialog is null && !Open())
            return;

        _dialog!.Title = _lines.Title;
        _dialog.CloseButtonText = _lines.CloseButtonText;
        _body!.Children.Clear();
        foreach (var line in _lines.Lines)
        {
            if (line.IsHidden)
                continue;
            // The words on the left and, for a wait, the time and the spinner together on the right.
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var (text, time) = line.IsWaiting ? StatusPopupLines.SplitTime(line.Text) : (line.Text, string.Empty);
            // A fixed width, and a wait's every line cut to one line with an ellipsis, so a line that changes twice a second never resizes the popup;
            // a result wraps, since it is read once and in full.
            var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Width = TextWidth };
            if (_lines.Title != line.Title)
                words.Children.Add(new TextBlock { Text = line.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (line.IsWaiting)
                foreach (string part in text.Split('\n'))
                    words.Children.Add(new TextBlock { Text = part, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
            else
                words.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            row.Children.Add(words);
            if (line.IsWaiting)
            {
                var wheel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                if (time.Length > 0)
                    wheel.Children.Add(new TextBlock { Text = time, VerticalAlignment = VerticalAlignment.Center });
                wheel.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(wheel, 1);
                row.Children.Add(wheel);
            }
            _body.Children.Add(row);
        }
    }

    private const double TextWidth = 420;

    private bool Open()
    {
        if (root() is not { } xamlRoot)
            return false;

        _body = new StackPanel { Spacing = 14 };
        var dialog = new ContentDialog { Content = _body, XamlRoot = xamlRoot };

        // Escape would otherwise dismiss a wait that has to finish, and whatever stands behind it would look stuck.
        dialog.Closing += (_, args) =>
        {
            if (!ReferenceEquals(_dialog, dialog))
                return;
            if (!_lines.CanClose)
            {
                args.Cancel = true;
                return;
            }
            _lines.CloseByPerson();
            _dialog = null;
        };

        _dialog = dialog;
        _ = ShowAsync(dialog);
        return true;
    }

    private async Task ShowAsync(ContentDialog dialog)
    {
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            // Another dialog is open; the work still goes on, and its page and the footer still say why.
            logFailure($"The {dialog.Title} popup could not be shown: {ex.Message}");
            if (ReferenceEquals(_dialog, dialog))
                _dialog = null;
        }
    }
}
