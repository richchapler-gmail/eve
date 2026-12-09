using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Functions;

// json.dumps with Python's defaults (", " and ": " separators, ensure_ascii), for failure messages and stored JSON columns.
// Kept to Python's characters so a caller that matches on a failure's text, and rows already stored, read the same.
public static class PythonJsonText
{
    public static string Dumps(JsonNode? node) => Dumps(node, compact: false, sortKeys: false);

    // compact is separators=(",", ":") and sortKeys is sort_keys=True, which the stored columns ported from Python were written with.
    public static string Dumps(JsonNode? node, bool compact, bool sortKeys)
    {
        var text = new StringBuilder();
        Write(node, text, compact ? "," : ", ", compact ? ":" : ": ", sortKeys);
        return text.ToString();
    }

    // repr(float): the shortest digits that read back as the same double, in Python's fixed or exponent layout.
    public static string FloatRepr(double value)
    {
        if (double.IsNaN(value))
            return "nan";
        if (double.IsInfinity(value))
            return value > 0 ? "inf" : "-inf";
        if (value == 0)
            return double.IsNegative(value) ? "-0.0" : "0.0";

        string shortest = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        int exponentAt = shortest.IndexOfAny(['E', 'e']);
        string mantissa = exponentAt < 0 ? shortest : shortest[..exponentAt];
        int exponent = exponentAt < 0 ? 0 : int.Parse(shortest[(exponentAt + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

        int pointAt = mantissa.IndexOf('.');
        string whole = pointAt < 0 ? mantissa : mantissa[..pointAt];
        string digits = whole + (pointAt < 0 ? string.Empty : mantissa[(pointAt + 1)..]);
        int decimalPoint = whole.Length + exponent;

        int leadingZeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        decimalPoint -= leadingZeros;

        var text = new StringBuilder(value < 0 ? "-" : string.Empty);

        // Python switches to an exponent below 1e-4 and from 1e16 up.
        if (decimalPoint <= -4 || decimalPoint > 16)
        {
            text.Append(digits[0]);
            if (digits.Length > 1)
                text.Append('.').Append(digits, 1, digits.Length - 1);
            int shown = decimalPoint - 1;
            text.Append('e').Append(shown < 0 ? '-' : '+').Append(Math.Abs(shown).ToString("00", CultureInfo.InvariantCulture));
        }
        else if (decimalPoint <= 0)
        {
            text.Append("0.").Append('0', -decimalPoint).Append(digits);
        }
        else if (decimalPoint >= digits.Length)
        {
            text.Append(digits).Append('0', decimalPoint - digits.Length).Append(".0");
        }
        else
        {
            text.Append(digits, 0, decimalPoint).Append('.').Append(digits, decimalPoint, digits.Length - decimalPoint);
        }

        return text.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder text, string itemSeparator, string keySeparator, bool sortKeys)
    {
        switch (JsonKinds.KindOf(node))
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                text.Append("null");
                return;
            case JsonValueKind.True:
                text.Append("true");
                return;
            case JsonValueKind.False:
                text.Append("false");
                return;
            case JsonValueKind.String:
                WriteString(node!.GetValue<string>(), text);
                return;
            case JsonValueKind.Number:
                // A float built in code writes as Python writes a float, 90.0 rather than 90; a parsed number keeps its own text.
                var number = node!.AsValue();
                if (!number.TryGetValue<JsonElement>(out _) && number.TryGetValue<double>(out double real))
                    text.Append(FloatRepr(real));
                else
                    text.Append(node.ToJsonString());
                return;
            case JsonValueKind.Array:
                text.Append('[');
                bool firstItem = true;
                foreach (var item in (JsonArray)node!)
                {
                    if (!firstItem)
                        text.Append(itemSeparator);
                    firstItem = false;
                    Write(item, text, itemSeparator, keySeparator, sortKeys);
                }
                text.Append(']');
                return;
            case JsonValueKind.Object:
                text.Append('{');
                bool firstProperty = true;
                var properties = sortKeys
                    ? ((JsonObject)node!).OrderBy(property => property.Key, StringComparer.Ordinal)
                    : (IEnumerable<KeyValuePair<string, JsonNode?>>)(JsonObject)node!;
                foreach (var property in properties)
                {
                    if (!firstProperty)
                        text.Append(itemSeparator);
                    firstProperty = false;
                    WriteString(property.Key, text);
                    text.Append(keySeparator);
                    Write(property.Value, text, itemSeparator, keySeparator, sortKeys);
                }
                text.Append('}');
                return;
        }
    }

    private static void WriteString(string value, StringBuilder text)
    {
        text.Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (character < ' ' || character > '\u007f')
                        text.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        text.Append(character);
                    break;
            }
        }
        text.Append('"');
    }
}
