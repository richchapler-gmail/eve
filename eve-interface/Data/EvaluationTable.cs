using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// The text sent to the Evaluations table and the reading of what comes back. A save is a new row one version up, and so is a delete, which marks the evaluation deleted and keeps its runs.
// eve-documentation/DECISIONS.md#decision-test-cases-are-versioned-rows-in-data-explorer
public static class EvaluationTable
{
    // The latest version of every evaluation, the most recently created first, by when its first version was saved, so an edit never moves it;
    // Evaluation comes back as JSON text so it is read by EvaluationJson and nothing else.
    public static string LatestQuery { get; } =
        $"{EveTables.Evaluations} | summarize arg_max(Version, *), CreatedAt = min(SavedAt) by Id | where isnull(Evaluation.deletedAt) | order by CreatedAt desc, Id asc | project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = tostring(Evaluation), CreatedAt";

    // Every version of one evaluation, newest first.
    public static string HistoryQuery(string id)
        => $"{EveTables.Evaluations} | where Id == {KustoText.Quote(id)} | order by Version desc | project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = tostring(Evaluation)";

    // The highest version saved under an id, read just before a save so the new row is one above whatever is there now.
    public static string HighestVersionQuery(string id)
        => $"{EveTables.Evaluations} | where Id == {KustoText.Quote(id)} | summarize Version = max(Version)";

    // No rows, or a null max, is no version yet.
    public static int ReadHighestVersion(IReadOnlyList<KustoRow> rows)
        => rows.Count > 0 && int.TryParse(rows[0].Text("Version"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int version) ? version : 0;

    // Column order is the table's, because .set-or-append matches positionally; the JSON travels as a string and parse_json makes it dynamic.
    public static string AppendCommand(Evaluation evaluation)
    {
        var tidy = EvaluationJson.Tidy(evaluation);
        string savedAt = $"datetime({tidy.SavedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)})";
        string category = JsonSerializer.Serialize(tidy.Category, EvaluationCategoryOptions).Trim('"');

        return $@".set-or-append {EveTables.Evaluations} <|
datatable(Id: string, Version: int, SavedAt: datetime, SavedBy: string, Name: string, Category: string, EvaluationSnapshotJson: string)
[
    {KustoText.Quote(tidy.Id)}, int({tidy.Version.ToString(CultureInfo.InvariantCulture)}), {savedAt}, {KustoText.Quote(tidy.SavedBy)}, {KustoText.Quote(tidy.Name)}, {KustoText.Quote(category)}, {KustoText.Quote(EvaluationJson.Write(tidy))}
]
| project Id, Version, SavedAt, SavedBy, Name, Category, Evaluation = parse_json(EvaluationSnapshotJson)";
    }

    // A row whose Evaluation cannot be read is named in Unreadable rather than dropped, so a broken save is seen and not mistaken for no save.
    // When each evaluation's first version was saved, which the latest version's snapshot does not carry.
    public static IReadOnlyDictionary<string, DateTimeOffset> ReadCreated(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Text("Id") is { Length: > 0 } && row.Time("CreatedAt") is not null)
            .GroupBy(row => row.Text("Id")!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Time("CreatedAt")!.Value, StringComparer.Ordinal);

    public static (IReadOnlyList<Evaluation> Cases, IReadOnlyList<string> Unreadable) Read(IReadOnlyList<KustoRow> rows)
    {
        var cases = new List<Evaluation>();
        var unreadable = new List<string>();

        foreach (var row in rows)
        {
            string id = row.Text("Id") ?? string.Empty;
            string version = row.Text("Version") ?? "?";

            try
            {
                cases.Add(EvaluationJson.Read(row.Text("Evaluation") ?? string.Empty));
            }
            catch (JsonException exception)
            {
                unreadable.Add($"{id} version {version}: {exception.Message}");
            }
        }

        return (cases, unreadable);
    }

    // The Category column holds the same camelCase value the JSON does, so a query can filter on it without reading Evaluation.
    private static readonly JsonSerializerOptions EvaluationCategoryOptions = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };
}
