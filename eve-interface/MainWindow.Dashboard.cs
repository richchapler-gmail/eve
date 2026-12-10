using System;
using System.IO;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

namespace maas;

// Data's Dashboard page: eve's Data Explorer dashboard as Data Explorer draws it, the report pages that need no code here.
// The person signs in to Data Explorer inside the page once; its profile is kept with the Graph page's.
public sealed partial class MainWindow
{
    private WebView2? _dashboardWebView;

    private async void DashboardTabButton_Click(object sender, RoutedEventArgs e)
    {
        ShowTab(AppTab.Dashboard);
        string? address = DashboardAddress.Accept(LocalSetting.Read(DashboardAddress.SettingName));
        if (address is null)
        {
            SetFooterPageLine(AppTab.Dashboard, "Dashboard: no address yet");
            return;
        }
        DashboardAddressTextBox.Text = address;
        await OpenDashboardAsync(address);
    }

    private async void DashboardOpenButton_Click(object sender, RoutedEventArgs e)
    {
        string? address = DashboardAddress.Accept(DashboardAddressTextBox.Text);
        if (address is null)
        {
            SetFooterPageLine(AppTab.Dashboard, $"Dashboard: not an address under https://{DashboardAddress.Host}/dashboards/");
            return;
        }
        LocalSetting.Write(DashboardAddress.SettingName, address);
        await OpenDashboardAsync(address);
    }

    private async Task OpenDashboardAsync(string address)
    {
        try
        {
            if (_dashboardWebView is null)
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
                _dashboardWebView = webView;
            }

            DashboardHintTextBlock.Visibility = Visibility.Collapsed;
            _dashboardWebView.CoreWebView2.Navigate(address);
            SetFooterPageLine(AppTab.Dashboard, string.Empty);
        }
        catch (Exception exception)
        {
            _log.Error($"Dashboard could not open: {exception}");
            SetFooterPageLine(AppTab.Dashboard, $"Dashboard: could not open, {exception.Message}");
        }
    }
}
