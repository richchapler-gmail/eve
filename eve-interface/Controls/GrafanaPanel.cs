using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// One Grafana panel in a page's own layout, opened as a page of its own rather than framed, which Managed Grafana refuses.
// eve-documentation/DECISIONS.md#decision-dashboards-are-grafana-files-deploy-all-publishes
public sealed class GrafanaPanel : Grid
{
    public static readonly DependencyProperty AddressProperty = DependencyProperty.Register(nameof(Address), typeof(string), typeof(GrafanaPanel),
        new PropertyMetadata(null, (panel, _) => ((GrafanaPanel)panel).Show()));

    private WebView2? _webView;

    public GrafanaPanel()
    {
        Loaded += (_, _) => Show();
        Unloaded += (_, _) => Close();
    }

    public string? Address
    {
        get => (string?)GetValue(AddressProperty);
        set => SetValue(AddressProperty, value);
    }

    private async void Show()
    {
        // A browser starts only in a page on screen; one bound before its page loads starts on Loaded.
        if (string.IsNullOrEmpty(Address) || !IsLoaded)
            return;
        try
        {
            if (_webView is null)
            {
                WebViewProfile.Use();
                _webView = new WebView2();
                Children.Add(_webView);
                await _webView.EnsureCoreWebView2Async();
            }
            _webView.CoreWebView2.Navigate(Address);
        }
        catch (Exception exception)
        {
            Children.Clear();
            _webView = null;
            Children.Add(new TextBlock { Text = $"Grafana: could not open, {exception.Message}", TextWrapping = TextWrapping.Wrap });
        }
    }

    // A panel's browser is let go with its page, so a list redrawn does not leave browsers running behind it.
    private void Close()
    {
        _webView?.Close();
        Children.Clear();
        _webView = null;
    }
}
