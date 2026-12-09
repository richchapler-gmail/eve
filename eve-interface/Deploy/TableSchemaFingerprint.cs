using System;
using System.Linq;
using System.Text.Json;


namespace maas.Deploy;

// A table's columns reduced to one comparable string of name and type in order, so a step can tell whether an existing table has the schema it expects.
public static class TableSchemaFingerprint
{
    // The schema column is found by name, not index, because the first cell is the table's name.
    public static string Columns(string showTableSchemaAsJsonResponse)
    {
        using var document = JsonDocument.Parse(showTableSchemaAsJsonResponse);

        var table = document.RootElement.GetProperty("Tables")[0];
        var columns = table.GetProperty("Columns");

        int schemaColumn = -1;

        for (int i = 0; i < columns.GetArrayLength(); i++)
        {
            if (string.Equals(columns[i].GetProperty("ColumnName").GetString(), "Schema", StringComparison.Ordinal))
            {
                schemaColumn = i;
                break;
            }
        }

        if (schemaColumn < 0)
            throw new InvalidOperationException("`.show table ... schema as json` returned no Schema column.");

        // The schema arrives as a JSON string INSIDE the JSON response, so it is parsed twice.
        string schemaJson = table.GetProperty("Rows")[0][schemaColumn].GetString() ?? string.Empty;

        using var schema = JsonDocument.Parse(schemaJson);

        return string.Join(
            ",",
            schema.RootElement.GetProperty("OrderedColumns").EnumerateArray()
                .Select(column => $"{column.GetProperty("Name").GetString()}:{column.GetProperty("CslType").GetString()}"));
    }
}
