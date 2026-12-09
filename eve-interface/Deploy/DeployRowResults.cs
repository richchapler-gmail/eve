using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;


namespace maas.Deploy;

public sealed record DeployRowResultDetail(
    [property: JsonRequired] string Label,
    [property: JsonRequired] string Value);

public sealed record DeployRowResult(
    [property: JsonRequired] string Operation,
    [property: JsonRequired] DateTimeOffset CompletedAt,
    [property: JsonRequired] DeployStepState State,
    [property: JsonRequired] string Status,
    [property: JsonRequired] string Provenance,
    [property: JsonRequired] IReadOnlyList<DeployRowResultDetail> Details,
    [property: JsonRequired] IReadOnlyList<string> Evidence,
    [property: JsonRequired] bool DependencySucceeded)
{
    public string TargetIdentity { get; init; } = string.Empty;
}

public static class DeployRowResults
{
    public const string FileName = "deploy-row-results.json";

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eve", FileName);

    // Run timestamps do not change permanent resource identities; a different target never inherits proof.
    public static string TargetIdentityFor(DeployContext context)
        => JsonSerializer.Serialize(new[]
        {
            context.TenantId, context.SubscriptionId, context.Location, context.PermanentPrefix,
            context.AppRegistrationPrefix, context.FoundryAccountPrefix, context.FoundryProjectName,
            context.DeclaredStorageAccountName
        });

    public static bool SucceededFor(DeployRowResult result, string targetIdentity)
        => result.DependencySucceeded && DependencySucceeded(result.State, deployed: true)
            && !string.IsNullOrEmpty(result.TargetIdentity)
            && string.Equals(result.TargetIdentity, targetIdentity, StringComparison.Ordinal);

    public static bool DependencySucceeded(DeployStepState state, bool deployed)
        => state == DeployStepState.Confirmed || (deployed && state is
            DeployStepState.Unconfirmed or DeployStepState.NotProven);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new DeployStepStateJsonConverter() }
    };

    public static Dictionary<string, DeployRowResult> Load(string? path = null)
    {
        string fullPath = ResultPath(path);
        try
        {
            using var stream = File.OpenRead(fullPath);
            using var document = JsonDocument.Parse(stream);
            var legacyFoundRows = FindLegacyFoundRows(document.RootElement);
            stream.Position = 0;
            var results = JsonSerializer.Deserialize<Dictionary<string, DeployRowResult>>(stream, Options)
                ?? throw new JsonException("Deploy row results must be a dictionary.");
            Validate(results);
            foreach (string rowId in legacyFoundRows)
            {
                if (!results.TryGetValue(rowId, out DeployRowResult? result))
                    continue;

                results[rowId] = result with
                {
                    DependencySucceeded = true,
                    Provenance = result.Provenance.StartsWith("found ", StringComparison.OrdinalIgnoreCase)
                        ? "confirmed " + result.Provenance["found ".Length..]
                        : result.Provenance
                };
            }
            return new Dictionary<string, DeployRowResult>(results, StringComparer.Ordinal);
        }
        catch (FileNotFoundException)
        {
            return new Dictionary<string, DeployRowResult>(StringComparer.Ordinal);
        }
        catch (DirectoryNotFoundException)
        {
            return new Dictionary<string, DeployRowResult>(StringComparer.Ordinal);
        }
    }

    // This replaces only the caller's row-result snapshot, never a deployment's captured values.
    public static void Write(IReadOnlyDictionary<string, DeployRowResult> results, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        string fullPath = ResultPath(path);
        Validate(results);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string writingPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".writing";
        try
        {
            using (var stream = new FileStream(writingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, results, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(writingPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(writingPath))
                File.Delete(writingPath);
        }
    }

    private static string ResultPath(string? path)
    {
        string fullPath = Path.GetFullPath(path ?? DefaultPath);
        string fileName = Path.GetFileName(fullPath);
        if (fileName.StartsWith("eve-deploy.result", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Deploy row results cannot use a protected deployment record.", nameof(path));
        return fullPath;
    }

    private static void Validate(IReadOnlyDictionary<string, DeployRowResult> results)
    {
        foreach (var pair in results)
        {
            var result = pair.Value;
            if (string.IsNullOrWhiteSpace(pair.Key) || result == null || result.Operation == null ||
                result.Status == null || result.Provenance == null || result.Details == null || result.Evidence == null ||
                !Enum.IsDefined(result.State))
                throw new JsonException($"Invalid deploy row result '{pair.Key}'.");
            foreach (var detail in result.Details)
                if (detail == null || detail.Label == null || detail.Value == null)
                    throw new JsonException($"Invalid deploy row detail '{pair.Key}'.");
            foreach (string evidence in result.Evidence)
                if (evidence == null)
                    throw new JsonException($"Invalid deploy row evidence '{pair.Key}'.");
        }
    }

    private static HashSet<string> FindLegacyFoundRows(JsonElement root)
    {
        var rows = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object)
            return rows;

        foreach (JsonProperty row in root.EnumerateObject())
        {
            if (row.Value.ValueKind != JsonValueKind.Object || !row.Value.TryGetProperty("State", out JsonElement state))
                continue;

            if (state.ValueKind == JsonValueKind.String &&
                string.Equals(state.GetString(), "Found", StringComparison.OrdinalIgnoreCase))
                rows.Add(row.Name);
            else if (state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out int numericState) && numericState == 3)
                rows.Add(row.Name);
        }

        return rows;
    }

    private sealed class DeployStepStateJsonConverter : JsonConverter<DeployStepState>
    {
        public override DeployStepState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? name = reader.GetString();
                if (string.Equals(name, "Found", StringComparison.OrdinalIgnoreCase))
                    return DeployStepState.Confirmed;
                if (Enum.TryParse(name, ignoreCase: true, out DeployStepState parsed) &&
                    Enum.IsDefined(typeof(DeployStepState), parsed))
                    return parsed;
            }
            else if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int numericState))
            {
                if (numericState == 3)
                    return DeployStepState.Confirmed;

                var parsed = (DeployStepState)numericState;
                if (Enum.IsDefined(typeof(DeployStepState), parsed))
                    return parsed;
            }

            throw new JsonException("Invalid deploy row state.");
        }

        public override void Write(Utf8JsonWriter writer, DeployStepState value, JsonSerializerOptions options)
        {
            if (!Enum.IsDefined(typeof(DeployStepState), value))
                throw new JsonException("Invalid deploy row state.");

            writer.WriteStringValue(value.ToString());
        }
    }
}
