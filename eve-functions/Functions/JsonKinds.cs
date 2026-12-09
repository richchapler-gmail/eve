using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Functions;

// Python's isinstance and truthiness tests over a JsonNode, because the function cores keep the Python semantics they were ported with.
// A parsed node and one built in code answer the same, so a test can hand either to the cores.
public static class JsonKinds
{
    public static JsonValueKind KindOf(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return JsonValueKind.Null;
            case JsonObject:
                return JsonValueKind.Object;
            case JsonArray:
                return JsonValueKind.Array;
        }

        var value = node.AsValue();

        if (value.TryGetValue<JsonElement>(out var element))
            return element.ValueKind;

        if (value.TryGetValue<string>(out _) || value.TryGetValue<char>(out _))
            return JsonValueKind.String;

        if (value.TryGetValue<bool>(out bool flag))
            return flag ? JsonValueKind.True : JsonValueKind.False;

        return JsonValueKind.Number;
    }

    public static bool IsString(JsonNode? node) => KindOf(node) == JsonValueKind.String;

    public static bool IsBoolean(JsonNode? node) => KindOf(node) is JsonValueKind.True or JsonValueKind.False;

    public static bool IsNumber(JsonNode? node) => KindOf(node) == JsonValueKind.Number;

    // The string a str-typed value holds, or null when the value is not a string.
    public static string? StringOrNull(JsonNode? node)
        => IsString(node) ? node!.GetValue<string>() : null;

    // Python's int, which excludes bool and float: 20 counts, 20.0 and "20" do not.
    public static bool TryReadInteger(JsonNode? node, out long value)
    {
        value = 0;

        if (!IsNumber(node))
            return false;

        var number = node!.AsValue();

        if (number.TryGetValue<JsonElement>(out var element))
        {
            string raw = element.GetRawText();
            if (raw.IndexOfAny(['.', 'e', 'E']) >= 0)
                return false;

            return element.TryGetInt64(out value);
        }

        if (number.TryGetValue<long>(out value))
            return true;

        if (number.TryGetValue<int>(out int small))
        {
            value = small;
            return true;
        }

        return false;
    }

    // Any int or float as a double, so int(value) and float(value) can be ported; bool is not a number here.
    public static bool TryReadDouble(JsonNode? node, out double value)
    {
        value = 0;

        if (!IsNumber(node))
            return false;

        var number = node!.AsValue();

        if (number.TryGetValue<JsonElement>(out var element))
            return element.TryGetDouble(out value);

        if (number.TryGetValue<double>(out value))
            return true;

        try
        {
            value = Convert.ToDouble(number.GetValue<object>(), CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }
    }

    // Python's bool(value): None, False, 0, "", [] and {} are false and everything else is true.
    public static bool IsTruthy(JsonNode? node)
    {
        switch (KindOf(node))
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            case JsonValueKind.False:
                return false;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.String:
                return node!.GetValue<string>().Length > 0;
            case JsonValueKind.Array:
                return ((JsonArray)node!).Count > 0;
            case JsonValueKind.Object:
                return ((JsonObject)node!).Count > 0;
            default:
                return TryReadDouble(node, out double number) && number != 0;
        }
    }

    // Python's str(value), which is also what an f-string writes: None, True, 90.0, the text itself.
    public static string PythonFormat(JsonNode? node)
    {
        switch (KindOf(node))
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "None";
            case JsonValueKind.True:
                return "True";
            case JsonValueKind.False:
                return "False";
            case JsonValueKind.String:
                return node!.GetValue<string>();
            case JsonValueKind.Number:
                if (TryReadInteger(node, out long whole))
                    return whole.ToString(CultureInfo.InvariantCulture);
                return TryReadDouble(node, out double real) ? PythonJsonText.FloatRepr(real) : node!.ToJsonString();
            default:
                return PythonJsonText.Dumps(node);
        }
    }

    // Python's str(value or ""): a falsy value is empty and anything else is its str().
    public static string PythonText(JsonNode? node) => IsTruthy(node) ? PythonFormat(node) : string.Empty;

    // str(a or b or .. or ""), the fallback chain the Python cores read a row's alternative column names with.
    public static string FirstText(params JsonNode?[] nodes)
    {
        foreach (var node in nodes)
        {
            if (IsTruthy(node))
                return PythonText(node);
        }

        return string.Empty;
    }

    // float(value) as Python reads it: a number, a bool, or a string holding a number; anything else is not a float.
    public static bool TryReadPythonFloat(JsonNode? node, out double value)
    {
        value = 0;

        if (IsBoolean(node))
        {
            value = IsTruthy(node) ? 1 : 0;
            return true;
        }

        if (StringOrNull(node) is { } text)
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        return TryReadDouble(node, out value);
    }

    // The node's own copy, because a JsonNode can sit under only one parent.
    public static JsonNode? Copy(JsonNode? node) => node?.DeepClone();

    // A Python slice text[:length], so a truncated message is the same length as the function's.
    public static string Truncate(string? text, int length)
        => string.IsNullOrEmpty(text) ? string.Empty : text.Length <= length ? text : text[..length];
}
