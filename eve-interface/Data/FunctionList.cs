using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One function of the function app, as its own attributes declare it: what calls it, HTTP or an Event Hub, and what it does.
public sealed record AppFunction(string Name, string CalledBy, string Description);

// get_functions' command and its answer: every function eve has, in the function app and in Data Explorer, each read from where it runs, so a new
// one is listed the day it is deployed. decision-lists-of-tables-and-functions-are-read-live-not-drawn
public static class FunctionList
{
    public const string FunctionName = "get_functions";

    public const string DataExplorerCommand = ".show functions | project Name, Parameters, Folder, DocString";

    public static JsonObject Answer(IEnumerable<AppFunction> app, IReadOnlyList<KustoRow> dataExplorer, string? refusal = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(dataExplorer);
        var held = app.Select(function => (function.Name, LivesIn: "Function App", function.CalledBy, function.Description))
            .Concat(dataExplorer.Select(row => (Name: row.Text("Name") ?? string.Empty, LivesIn: "Data Explorer", CalledBy: "Query", Description: row.Text("DocString") ?? string.Empty)))
            .OrderBy(function => function.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return new JsonObject
        {
            ["functions"] = new JsonArray(held.Select(function => (JsonNode?)new JsonObject
            {
                ["function"] = function.Name,
                ["livesIn"] = function.LivesIn,
                ["calledBy"] = function.CalledBy,
                ["description"] = function.Description
            }).ToArray()),
            ["notes"] = refusal is null ? new JsonArray() : new JsonArray($"Data Explorer's functions could not be read, so they are not listed: {refusal}")
        };
    }
}
