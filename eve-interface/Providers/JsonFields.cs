using System.Text.Json;

namespace maas.Providers;

// A named field of a function's JSON reply, read the one way every client reads it: absent, or of another kind, is null, 0 or false,
// never an exception, so a reply missing a field is reported by the client that needed it.
public static class JsonFields
{
    public static string? GetString(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var element)
           && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    public static long GetLong(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var element)
           && element.ValueKind == JsonValueKind.Number
            ? element.GetInt64()
            : 0;

    // Null is a real answer: an unscored turn has no average, and reading it as 0.0 would sort it as the worst.
    public static double? GetDouble(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var element)
           && element.ValueKind == JsonValueKind.Number
            ? element.GetDouble()
            : null;

    public static double GetDoubleOrZero(JsonElement root, string name)
        => GetDouble(root, name) ?? 0;

    public static bool GetBool(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var element)
           && element.ValueKind == JsonValueKind.True;
}
