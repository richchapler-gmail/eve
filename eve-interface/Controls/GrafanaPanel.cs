using System;
using System.Threading.Tasks;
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

    // One panel signs in for all: the first to open goes to Grafana while the rest wait, and opens tall while Entra asks for the account;
    // once it reaches Grafana, the profile they share holds Grafana's session and the rest open signed in.
    private static TaskCompletionSource<bool>? _signedIn;
    private static GrafanaPanel? _signingIn;
    private const double SignInHeight = 480;
    private double _heightBeforeSignIn = double.NaN;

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
        string address = Address;
        try
        {
            if (_webView is null)
            {
                WebViewProfile.Use();
                // White while it waits its turn to sign in, as the box around it is, rather than the browser's black.
                _webView = new WebView2 { DefaultBackgroundColor = Microsoft.UI.Colors.White };
                Children.Add(_webView);
                await _webView.EnsureCoreWebView2Async();
                await _webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(HideBranding);
            }
            if (_signedIn is null)
            {
                _signedIn = new TaskCompletionSource<bool>();
                _signingIn = this;
                _webView.CoreWebView2.NavigationCompleted += SigningIn_NavigationCompleted;
            }
            else if (_signingIn != this)
                await _signedIn.Task;
            if (_webView is not null && Address == address)
                _webView.CoreWebView2.Navigate(address);
        }
        catch (Exception exception)
        {
            Children.Clear();
            _webView = null;
            Children.Add(new TextBlock { Text = $"Grafana: could not open, {exception.Message}", TextWrapping = TextWrapping.Wrap });
        }
    }

    // Reaching a Grafana page other than its sign-in is the sign-in done; anywhere else, Entra or Grafana's /login, is room asked to sign in.
    private void SigningIn_NavigationCompleted(Microsoft.Web.WebView2.Core.CoreWebView2 sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!Uri.TryCreate(sender.Source, UriKind.Absolute, out var at) || !Uri.TryCreate(Address, UriKind.Absolute, out var grafana))
            return;
        bool signedIn = string.Equals(at.Host, grafana.Host, StringComparison.OrdinalIgnoreCase) && !at.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase);
        if (!signedIn)
        {
            if (double.IsNaN(_heightBeforeSignIn))
            {
                _heightBeforeSignIn = Height;
                Height = SignInHeight;
            }
            return;
        }
        sender.NavigationCompleted -= SigningIn_NavigationCompleted;
        RestoreHeight();
        _signingIn = null;
        _signedIn?.TrySetResult(true);
    }

    private void RestoreHeight()
    {
        if (double.IsNaN(_heightBeforeSignIn))
            return;
        Height = _heightBeforeSignIn;
        _heightBeforeSignIn = double.NaN;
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
        // A panel closed before it signed in lets the others go on and try for themselves, and the next to open signs in again.
        if (_signingIn == this)
        {
            _signingIn = null;
            var waiting = _signedIn;
            _signedIn = null;
            waiting?.TrySetResult(false);
            RestoreHeight();
        }
        _webView?.Close();
        Children.Clear();
        _webView = null;
    }
}
