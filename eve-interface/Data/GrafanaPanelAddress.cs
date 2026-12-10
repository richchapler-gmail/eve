using System;

namespace maas.Data;

// Where one Grafana panel is shown alone, in the app's light theme, so a page swaps a piece of its own drawing for a panel and keeps the rest.
public static class GrafanaPanelAddress
{
    // The discovered key Deploy All writes the Managed Grafana address under.
    public const string EndpointKey = "grafanaEndpoint";

    public const string WordsDashboard = "maas-words";
    public const int UniversalDependenciesPanel = 6;
    public const int WordsTotalPanel = 10;
    public const string LocationsDashboard = "maas-locations";
    public const int GeoNamesPanel = 4;

    // Each lexicon's own panel on the Words dashboard, by the lexicon's key, which is also its Source in the Words table.
    private static readonly System.Collections.Generic.Dictionary<string, int> LexiconPanels = new(StringComparer.Ordinal)
    {
        [LexiconSources.Treebank] = UniversalDependenciesPanel,
        [LexiconSources.WordNet] = 7,
        [LexiconSources.Wiktionary] = 8,
        [LexiconSources.Brown] = 9,
    };

    // A lexicon's panel, or null for a lexicon the dashboard does not draw, which keeps the app's own bar.
    public static string? ForLexicon(string? endpoint, string lexiconKey)
        => LexiconPanels.TryGetValue(lexiconKey, out int panel) ? For(endpoint, WordsDashboard, panel) : null;

    // The panel's address, or null when there is no Grafana to show it, so the page keeps drawing the piece itself.
    public static string? For(string? endpoint, string dashboardUid, int panelId)
        => Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var root) && root.Scheme == Uri.UriSchemeHttps
            ? $"{root.AbsoluteUri.TrimEnd('/')}/d-solo/{Uri.EscapeDataString(dashboardUid)}/panel?orgId=1&panelId={panelId}&theme=light"
            : null;
}
