using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// One yes-or-no question waiting on the owner: its words as he reads them, and when they were last saved, so an answer is held to the words he saw.
// InApproveAll is false unless the line says otherwise, so a question nobody judged waits for its own press.
public sealed record Approval(string ItemId, string SavedAt, string Question, string Words, bool InApproveAll = false);

// The questions as eve-deploy prints them and eve-service reads them, one line among whatever else eve-deploy says.
public static class ApprovalList
{
    private const string Mark = "Approvals: ";
    public const string InApproveAllField = "inApproveAll";

    public static string Line(JsonArray questions) => Mark + questions.ToJsonString();

    // Null when no line holds them, so a run that said nothing is not read as nothing waiting.
    public static IReadOnlyList<Approval>? Read(string output)
    {
        string? line = output.Split('\n').Select(said => said.Trim()).LastOrDefault(said => said.StartsWith(Mark, StringComparison.Ordinal));
        if (line is null)
            return null;
        try
        {
            return (JsonNode.Parse(line[Mark.Length..]) as JsonArray)?.OfType<JsonObject>()
                .Select(question => new Approval(Text(question, "itemId"), Text(question, "savedAt"), Text(question, "question"), Text(question, "words"),
                    question[InApproveAllField] is JsonValue flag && flag.TryGetValue(out bool all) && all)).ToList();
        }
        catch (JsonException) { return null; }
    }

    // His answer as answer_approval reads it, with the very words he was shown, so a question reworded since is not answered by it.
    public static string Answer(Approval shown, bool yes)
        => new JsonObject { ["itemId"] = shown.ItemId, ["readAt"] = shown.SavedAt, ["question"] = shown.Question, ["words"] = shown.Words, ["answer"] = yes ? "Yes" : "No" }.ToJsonString();

    private static string Text(JsonObject question, string name) => question[name]?.ToString() ?? string.Empty;
}
