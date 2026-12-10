using System;

namespace maas.Data;

// The address the Dashboard page keeps: a Data Explorer dashboard and nothing else, so a page wandered to is never what reopens.
public static class DashboardAddress
{
    public const string SettingName = "Dashboard.Address";
    public const string Host = "dataexplorer.azure.com";

    // Data Explorer's list of dashboards, where eve-dashboard.json is imported once; the one opened from it is kept.
    public const string List = "https://" + Host + "/dashboards";

    // The address as it will be opened, or null when it is not one of Data Explorer's dashboards.
    public static string? Accept(string? pasted)
    {
        if (!Uri.TryCreate(pasted?.Trim(), UriKind.Absolute, out var uri))
            return null;
        return uri.Scheme == Uri.UriSchemeHttps && string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/dashboards/", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.Length > "/dashboards/".Length
            ? uri.AbsoluteUri
            : null;
    }
}
