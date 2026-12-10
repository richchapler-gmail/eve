using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace maas.Deploy;

// eve's dashboards as files: each Grafana dashboard in Deploy/Grafana, embedded at build, with what Grafana's API is sent to add the
// Data Explorer data source and publish each one. Free of HTTP, so what is sent is tested without Grafana.
public static class GrafanaDashboardFiles
{
    public const string ResourcePrefix = "eve.Deploy.Grafana.";
    public const string DataSourceUid = "maas-data-explorer";
    public const string DataSourceType = "grafana-azure-data-explorer-datasource";

    // Azure Managed Grafana's own audience, for an Entra token its API accepts.
    public const string Scope = "https://dashboard.azure.com/.default";

    // A dashboard carries its file's fingerprint in its description, so a deploy replaces only what changed.
    public const string FingerprintMark = "fingerprint ";

    public sealed record DashboardFile(string Uid, string Title, string Json, string Fingerprint);

    public static IReadOnlyList<DashboardFile> All()
        => typeof(GrafanaDashboardFiles).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => Read(ArmTemplateDeployment.ReadEmbedded(name)))
            .ToList();

    public static DashboardFile Read(string json)
    {
        var dashboard = JsonNode.Parse(json)!.AsObject();
        string uid = dashboard["uid"]?.GetValue<string>() ?? throw new InvalidOperationException("A dashboard file has no uid, so Grafana could not tell it from another.");
        string title = dashboard["title"]?.GetValue<string>() ?? uid;
        return new DashboardFile(uid, title, json, Fingerprint(json));
    }

    // The file and the house style together, so a change to either republishes the dashboard.
    public static string Fingerprint(string json)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json.Replace("\r\n", "\n") + "\n" + GrafanaStyle.Signature))).ToLowerInvariant()[..16];

    // What POST /api/dashboards/db is sent: the file, marked with its fingerprint, replacing whatever holds its uid.
    public static JsonObject PublishBody(DashboardFile file)
    {
        var dashboard = JsonNode.Parse(file.Json)!.AsObject();
        dashboard["id"] = null;
        dashboard["description"] = FingerprintMark + file.Fingerprint;
        foreach (var panel in (dashboard["panels"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            GrafanaStyle.Apply(panel);
        return new JsonObject
        {
            ["dashboard"] = dashboard,
            ["overwrite"] = true,
            ["message"] = $"Deploy All, {FingerprintMark}{file.Fingerprint}",
        };
    }

    // Whether GET /api/dashboards/uid/{uid} answered with this file's fingerprint.
    public static bool IsCurrent(string liveBody, DashboardFile file)
    {
        var live = JsonNode.Parse(liveBody)?["dashboard"]?["description"]?.GetValue<string>();
        return string.Equals(live, FingerprintMark + file.Fingerprint, StringComparison.Ordinal);
    }

    // The data source every dashboard names by uid, reading the database as Grafana's own identity.
    public static JsonObject DataSourceBody(string clusterUri, string database) => new()
    {
        ["uid"] = DataSourceUid,
        ["name"] = "Data Explorer",
        ["type"] = DataSourceType,
        ["access"] = "proxy",
        ["isDefault"] = true,
        ["jsonData"] = new JsonObject
        {
            ["clusterUrl"] = clusterUri.TrimEnd('/'),
            ["defaultDatabase"] = database,
            ["dataConsistency"] = "strongconsistency",
            ["azureCredentials"] = new JsonObject { ["authType"] = "msi" },
        },
    };

    // Whether GET /api/datasources/uid/{uid} answered with the cluster and database the deploy would set.
    public static bool DataSourceIsCurrent(string liveBody, string clusterUri, string database)
    {
        var jsonData = JsonNode.Parse(liveBody)?["jsonData"];
        return string.Equals(jsonData?["clusterUrl"]?.GetValue<string>()?.TrimEnd('/'), clusterUri.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            && string.Equals(jsonData?["defaultDatabase"]?.GetValue<string>(), database, StringComparison.Ordinal);
    }
}
