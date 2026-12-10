using System;
using System.IO;
using Windows.Storage;

namespace maas.Controls;

// One browser profile for every WebView2 in the app, so a sign-in on one page is kept for the others and between runs.
public static class WebViewProfile
{
    // Set by environment variable before the first WebView2 starts, since the WinUI environment has no three-argument CreateAsync; the install
    // folder is read only, so the profile lives under LocalFolder.
    public static void Use()
    {
        if (Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER") is not null)
            return;
        string userDataFolder = Path.Combine(ApplicationData.Current.LocalFolder.Path, "WebView2", "Graph");
        Directory.CreateDirectory(userDataFolder);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", userDataFolder);
    }
}
