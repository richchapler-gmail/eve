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
                await _webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(HideBranding);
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

    // Grafana's own badge and the panel's hover menu, hidden in the app's browser only; the badge's one mark is its link to grafana.com.
    private const string HideBranding = """
        (() => {
          const hide = () => document.querySelectorAll('a[href*="grafana.com"]').forEach((link) => {
            link.style.display = 'none';
            if (link.parentElement && link.parentElement.childElementCount === 1) { link.parentElement.style.display = 'none'; }
          });
          new MutationObserver(hide).observe(document, { childList: true, subtree: true });
          const style = document.createElement('style');
          style.textContent = '[aria-label^="Menu for panel"], [data-testid*="panel-menu"], .show-on-hover { display: none !important; }';
          document.addEventListener('DOMContentLoaded', () => document.head.appendChild(style));
        })();
        """;

    // A panel's browser is let go with its page, so a list redrawn does not leave browsers running behind it.
    private void Close()
    {
        _webView?.Close();
        Children.Clear();
        _webView = null;
    }
}
