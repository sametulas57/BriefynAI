using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MeetingWeb.Services.Ai;

// The exact JSON text the model and providers receive: raw UTF-8 (no \uXXXX escapes), fixed separators and
// Python-style float text. Prompts embed this text, so changing its output changes what the model reads
// (ADR-0018 point 6: measure before changing). The golden-set tests pin it.
public static class PromptJson
{
    // compact = httpx's request encoding: json.dumps(ensure_ascii=False, separators=(",", ":")).
    public static string Dumps(JsonNode node, bool compact = false)
    {
        var result = new StringBuilder();
        Write(node, result, compact ? "," : ", ", compact ? ":" : ": ");
        return result.ToString();
    }

    private static void Write(JsonNode? node, StringBuilder result, string itemSeparator, string keySeparator)
    {
        switch (node)
        {
            case null:
                result.Append("null");
                break;
            case JsonObject obj:
                result.Append('{');
                var first = true;
                foreach (var (key, value) in obj)
                {
                    if (!first) result.Append(itemSeparator);
                    first = false;
                    WriteString(key, result);
                    result.Append(keySeparator);
                    Write(value, result, itemSeparator, keySeparator);
                }
                result.Append('}');
                break;
            case JsonArray array:
                result.Append('[');
                for (var i = 0; i < array.Count; i++)
                {
                    if (i > 0) result.Append(itemSeparator);
                    Write(array[i], result, itemSeparator, keySeparator);
                }
                result.Append(']');
                break;
            default:
                if (node.GetValueKind() == JsonValueKind.String)
                    WriteString(node.GetValue<string>(), result);
                else if (node.GetValueKind() == JsonValueKind.Number)
                    result.Append(Number((JsonValue)node));
                else
                    result.Append(node.ToJsonString());
                break;
        }
    }

    private static string Number(JsonValue value)
    {
        var raw = value.ToJsonString();
        var floating = value.TryGetValue<JsonElement>(out _)
            ? raw.IndexOfAny(['.', 'e', 'E']) >= 0
            : value.TryGetValue<double>(out _) || value.TryGetValue<float>(out _) || value.TryGetValue<decimal>(out _);
        if (!floating) return raw;

        var number = double.Parse(raw, CultureInfo.InvariantCulture);
        if (double.IsPositiveInfinity(number)) return "Infinity";
        if (double.IsNegativeInfinity(number)) return "-Infinity";
        var sign = double.IsNegative(number) ? "-" : "";
        var shortest = Math.Abs(number).ToString("R", CultureInfo.InvariantCulture);
        var scientific = shortest.Split('E');
        var mantissa = scientific[0];
        var exponent = scientific.Length == 2 ? int.Parse(scientific[1], CultureInfo.InvariantCulture) : 0;
        var point = mantissa.IndexOf('.');
        var digits = mantissa.Replace(".", "");
        var significant = digits.TrimStart('0');
        var position = (point < 0 ? mantissa.Length : point) + exponent - (digits.Length - significant.Length);
        digits = significant.TrimEnd('0');
        if (digits.Length == 0) return sign + "0.0";

        // Python uses scientific notation below 1e-4 and from 1e16, with a two-digit exponent.
        exponent = position - 1;
        if (exponent < -4 || exponent >= 16)
            return sign + digits[0] + (digits.Length > 1 ? "." + digits[1..] : "") + "e"
                + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString("D2", CultureInfo.InvariantCulture);
        if (position <= 0) return sign + "0." + new string('0', -position) + digits;
        if (position >= digits.Length) return sign + digits + new string('0', position - digits.Length) + ".0";
        return sign + digits.Insert(position, ".");
    }

    private static void WriteString(string value, StringBuilder result)
    {
        result.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': result.Append("\\\""); break;
                case '\\': result.Append("\\\\"); break;
                case '\n': result.Append("\\n"); break;
                case '\r': result.Append("\\r"); break;
                case '\t': result.Append("\\t"); break;
                case '\b': result.Append("\\b"); break;
                case '\f': result.Append("\\f"); break;
                default:
                    if (c < ' ') result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else result.Append(c);
                    break;
            }
        }
        result.Append('"');
    }
}
