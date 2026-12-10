using System;
using System.IO;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

namespace maas;

// Data's Dashboard page: eve's Data Explorer dashboard as Data Explorer draws it, the report pages that need no code here. It opens the last
// dashboard shown here, or Data Explorer's list of them, and keeps whichever dashboard is opened, so no address is ever typed.
public sealed partial class MainWindow
{
    private WebView2? _dashboardWebView;

    private async void DashboardTabButton_Click(object sender, RoutedEventArgs e)
    {
        ShowTab(AppTab.Dashboard);
        if (_dashboardWebView is not null)
            return;
        await OpenDashboardAsync(DashboardAddress.Accept(LocalSetting.Read(DashboardAddress.SettingName)) ?? DashboardAddress.List);
    }

    private async Task OpenDashboardAsync(string address)
    {
        try
        {
            var webView = new WebView2();
            DashboardWebViewHost.Children.Add(webView);
            // One profile with the Graph page's, set before the first WebView2 starts, so a sign-in here is kept between runs.
            if (Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER") is null)
            {
                string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2", "Graph");
                Directory.CreateDirectory(userDataFolder);
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", userDataFolder);
            }
            await webView.EnsureCoreWebView2Async();
            webView.CoreWebView2.SourceChanged += (_, _) =>
            {
                if (DashboardAddress.Accept(webView.CoreWebView2.Source) is { } opened)
                    LocalSetting.Write(DashboardAddress.SettingName, opened);
            };
            _dashboardWebView = webView;
            webView.CoreWebView2.Navigate(address);
            SetFooterPageLine(AppTab.Dashboard, string.Empty);
        }
        catch (Exception exception)
        {
            _log.Error($"Dashboard could not open: {exception}");
            SetFooterPageLine(AppTab.Dashboard, $"Dashboard: could not open, {exception.Message}");
        }
    }
}
