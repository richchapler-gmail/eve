using System;
using System.Globalization;
using System.Text;

namespace maas.Data;

// Kusto literals, written here and nowhere else: eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
public static class KustoText
{
    // The one string literal, double-quoted with a backslash before a quote, a backslash or a control character, never a doubled quote,
    // which joins 'I''m' into "Im": eve-documentation/DECISIONS.md#incident-a-doubled-quote-drops-the-apostrophe
    public static string Quote(string? value)
    {
        if (value == null)
            return "\"\"";

        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (char.IsControl(character))
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(character);
                    break;
            }
        }
        builder.Append('"');
        return builder.ToString();
    }

    // Typed KQL literals for the rows the tables append; a null is written as a typed null, since an unpriced cost is not the same as free.
    public static string Int(int value) => $"int({value.ToString(CultureInfo.InvariantCulture)})";

    public static string Time(DateTimeOffset? value)
        => value is { } time
            ? $"datetime({time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)})"
            : "datetime(null)";

    public static string Real(decimal? value)
        => value is { } number ? $"real({number.ToString(CultureInfo.InvariantCulture)})" : "real(null)";
}
