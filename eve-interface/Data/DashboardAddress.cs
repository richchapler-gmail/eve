using System;

namespace maas.Data;

// The address the Dashboard page opens: a Data Explorer dashboard and nothing else, so the page never becomes a browser for any address pasted.
public static class DashboardAddress
{
    public const string SettingName = "Dashboard.Address";
    public const string Host = "dataexplorer.azure.com";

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
