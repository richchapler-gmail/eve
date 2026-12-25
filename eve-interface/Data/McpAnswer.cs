using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// What an MCP tool answered, read from a Data Factory web call's output: the gateway answers as JSON, which the factory keeps as fields, or as a server-sent
// event, which it keeps as one string under Response.
public static class McpAnswer
{
    // The tool's own text, or null for an answer that is not one, an error's included.
    public static string? Text(string? webOutput)
    {
        if (Message(webOutput)?["result"] is not JsonObject result || result["isError"] is JsonValue failed && failed.TryGetValue(out bool isError) && isError)
            return null;
        return result["content"] is JsonArray content
            ? string.Concat(content.OfType<JsonObject>().Where(part => part["type"]?.ToString() == "text").Select(part => part["text"]?.ToString()))
            : null;
    }

    private static JsonObject? Message(string? webOutput)
    {
        if (Parsed(webOutput) is not { } output)
            return null;
        if (output["jsonrpc"] is not null)
            return output;
        return (output["Response"]?.ToString() ?? string.Empty).Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal))
            .Select(line => Parsed(line[5..])).LastOrDefault(message => message?["result"] is not null || message?["error"] is not null);
    }

    private static JsonObject? Parsed(string? text)
    {
        try { return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
