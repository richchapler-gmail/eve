using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// Declared values are read from the tracked appsettings.json overlaid by the untracked appsettings.local.json beside it, and written only to the local one,
// so a tenant or subscription never reaches a tracked file. See decision-declared-values-live-in-the-local-settings-file.
public static class DeclaredSettings
{
    public const string FileName = "appsettings.json";
    public const string LocalFileName = "appsettings.local.json";

    // The declared set, listed rather than inferred: a key here is never written into the deployment state file, and a key not here is never written here.
    // The test is whether a redeploy can produce the value; a value a step reads back from Azure is discovered, not declared.
    public static readonly string[] Keys =
    [
        "tenantId",
        "subscriptionId",
        "foundryTenantId",
        "storageAccountName",
        "overrides",
        "administrators",
        "eveUsers",
        "apiManagementPublisherName",
        "apiManagementPublisherEmail",
        HearthDevice.TrustedCertificateSetting,
        DeployBackupCertificate.CertificateSetting
    ];

    // Refused by every writer below so a secret can never be committed by accident: this file is committed and the state file sits under the repository folder.
    public const string SecretKey = "clientSecret";

    // One declared text, or null when it is missing or blank.
    public static string? Text(JsonObject root, string key)
        => root[key] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    // One declared list, empty when it is missing or not a list.
    public static JsonArray List(JsonObject root, string key)
        => root[key] as JsonArray ?? [];

    public static bool IsDeclared(string key)
        => Array.Exists(Keys, declared => string.Equals(declared, key, StringComparison.OrdinalIgnoreCase));

    public static bool IsSecret(string key)
        => string.Equals(key, SecretKey, StringComparison.OrdinalIgnoreCase);

    // The tracked file, found where RepositoryFolder finds every repository file, the same search AzureSignInService reads it by.
    public static string? FindPath()
        => RepositoryFolder.FindUpward(FileName) is { } folder ? Path.Combine(folder, FileName) : null;

    // Root is what is read; Own, when set, is the written file's keys alone, so a write never copies the tracked file's keys into the local one.
    // Own is the local file's own values and Tracked the tracked file's, when the two are layered, so a write can tell an override from a repeat.
    public sealed record Snapshot(JsonObject Root, string? Path, string? Problem, JsonObject? Own = null, JsonObject? Tracked = null)
    {
        public static Snapshot Empty { get; } = new([], null, null);

        // Only the declared keys, so a caller cannot read a prefix out of this and call it something a person chose.
        public JsonObject Declared()
        {
            var declared = new JsonObject();

            foreach (var pair in Root)
            {
                if (IsDeclared(pair.Key))
                    declared[pair.Key] = pair.Value?.DeepClone();
            }

            return declared;
        }
    }

    public static Snapshot Load()
    {
        string? path = FindPath();
        if (path is not null && IsTrial())
            return Snapshot.Empty with { Path = path, Problem = "trials must use LoadFrom with an explicit test file, not the tracked repository appsettings.json" };

        return LoadLayered(path);
    }

    // The tracked file with the local file's keys laid over it; the snapshot writes to the local file, which a missing file does not stop.
    public static Snapshot LoadLayered(string? trackedPath)
    {
        var tracked = LoadFrom(trackedPath);
        if (tracked.Problem is not null || trackedPath is null)
            return tracked;

        string localPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(trackedPath)!, LocalFileName);
        var local = File.Exists(localPath) ? LoadFrom(localPath) : new Snapshot([], localPath, null);
        if (local.Problem is not null)
            return local;

        var merged = (JsonObject)tracked.Root.DeepClone();
        LayOver(merged, local.Root);

        return new Snapshot(merged, localPath, null, local.Root, tracked.Root);
    }

    // An object in both files is laid over key by key, so a local gitHubDeploy naming only its prefix keeps the tracked file's resource group.
    internal static void LayOver(JsonObject under, JsonObject over)
    {
        foreach (var pair in over)
        {
            if (pair.Value is JsonObject overObject && under[pair.Key] is JsonObject underObject)
                LayOver(underObject, overObject);
            else
                under[pair.Key] = pair.Value?.DeepClone();
        }
    }

    public static Snapshot LoadFrom(string? path)
    {
        if (path is null)
            return Snapshot.Empty;

        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root)
                return Snapshot.Empty with { Path = path, Problem = "its root is not a JSON object" };

            return new Snapshot(root, path, null);
        }
        catch (Exception ex)
        {
            // No file and an unreadable file are different claims. See decision-a-failed-read-is-not-an-empty-result.
            return Snapshot.Empty with { Path = path, Problem = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    private static bool IsTrial()
        => AppDomain.CurrentDomain.GetAssemblies().Any(assembly =>
            assembly.GetName().Name?.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) == true ||
            string.Equals(assembly.GetName().Name, "Microsoft.TestPlatform.TestHost", StringComparison.OrdinalIgnoreCase));

    // Changes declared values and leaves every other key in the file alone, because this file also holds the naming prefixes.
    // Returns true when the values reached the file; failure says why, and a caller that captured something must fail rather than carry on.
    public static bool Update(IReadOnlyDictionary<string, JsonNode?> values, out string failure)
        => UpdateSnapshot(Load(), values, out failure);

    // Split from Update so a test can drive a snapshot it loaded from its own temp file, rather than
    // the one Update finds by walking up from the running binary, which a test shares with the app.
    public static bool UpdateSnapshot(Snapshot snapshot, IReadOnlyDictionary<string, JsonNode?> values, out string failure)
    {
        if (snapshot.Problem is { } problem)
        {
            failure = $"{FileName} could not be read ({problem}), so it was not modified.";
            return false;
        }

        if (snapshot.Path is null)
        {
            failure = $"{FileName} was not found above {RepositoryFolder.Searched()}, so there was nowhere to record a declared value.";
            return false;
        }

        foreach (var pair in values)
        {
            if (IsSecret(pair.Key))
            {
                failure = $"{SecretKey} must never be written to {FileName}.";
                return false;
            }

            if (!IsDeclared(pair.Key))
            {
                failure = $"{pair.Key} is not a declared value, so it does not belong in {FileName}.";
                return false;
            }

            foreach (var root in snapshot.Own is null ? new[] { snapshot.Root } : new[] { snapshot.Root, snapshot.Own })
            {
                // The local file holds only what differs from the tracked one, so a value a deploy repeats there cannot outlive the tracked file's next change.
                bool repeat = ReferenceEquals(root, snapshot.Own) && snapshot.Tracked is { } tracked && JsonNode.DeepEquals(tracked[pair.Key], pair.Value);
                if (pair.Value is null || repeat)
                    root.Remove(pair.Key);
                else
                    root[pair.Key] = pair.Value.DeepClone();
            }
        }

        return Write(snapshot.Path, snapshot.Own ?? snapshot.Root, out failure);
    }

    // Replaces the whole file through a sibling, so a reader never sees a partial file.
    private static bool Write(string path, JsonObject root, out string failure)
    {
        string writing = path + ".writing";

        try
        {
            File.WriteAllText(writing, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(writing, path, overwrite: true);

            failure = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(writing))
                    File.Delete(writing);
            }
            catch
            {
                // A leftover in-progress file is not worth failing a deployment over; the next write overwrites it.
            }
        }
    }
}
