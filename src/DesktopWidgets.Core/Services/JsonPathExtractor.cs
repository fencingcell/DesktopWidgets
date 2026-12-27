using System.Globalization;
using System.Text.Json;

namespace DesktopWidgets.Core.Services;

public static class JsonPathExtractor
{
    /// <summary>
    /// Extracts a scalar string representation from a JsonElement using simple dot/index syntax,
    /// e.g. "data.items[0].price", "$.rates.USD", "[0].title".
    /// </summary>
    public static string? Extract(JsonElement root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return FormatScalar(root);
        }

        var normalized = path.Trim();
        if (normalized.StartsWith("$.", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }
        else if (normalized.StartsWith('$'))
        {
            normalized = normalized[1..];
        }

        var current = root;
        var pos = 0;

        while (pos < normalized.Length)
        {
            if (normalized[pos] == '.')
            {
                pos++;
                continue;
            }

            if (normalized[pos] == '[')
            {
                var closeIdx = normalized.IndexOf(']', pos + 1);
                if (closeIdx < 0)
                {
                    return null;
                }

                var indexStr = normalized[(pos + 1)..closeIdx].Trim();
                if (!int.TryParse(indexStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var arrIdx) ||
                    arrIdx < 0 ||
                    current.ValueKind != JsonValueKind.Array ||
                    arrIdx >= current.GetArrayLength())
                {
                    return null;
                }

                current = current[arrIdx];
                pos = closeIdx + 1;
                continue;
            }

            var nextSep = pos;
            while (nextSep < normalized.Length && normalized[nextSep] != '.' && normalized[nextSep] != '[')
            {
                nextSep++;
            }

            var propName = normalized[pos..nextSep].Trim();
            if (propName.Length == 0 || current.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryGetPropertyCaseInsensitive(current, propName, out var next))
            {
                return null;
            }

            current = next;
            pos = nextSep;
        }

        return FormatScalar(current);
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? FormatScalar(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l)
            ? l.ToString(CultureInfo.InvariantCulture)
            : element.GetDouble().ToString("0.##", CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => element.GetRawText()
    };
}
