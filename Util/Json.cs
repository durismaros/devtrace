using System.Text.Json;

namespace DevTrace.Util;

/// <summary>Null-tolerant accessors for JsonElement: missing or wrongly-typed properties return defaults instead of throwing.</summary>
static class Json
{
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static JsonElement? Get(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static bool Has(this JsonElement e, string name) => e.Get(name) is not null;

    public static string? Str(this JsonElement e, string name) =>
        e.Get(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static long Long(this JsonElement e, string name, long fallback = 0)
    {
        if (e.Get(name) is not { } v) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.Number) return (long)v.GetDouble();
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s) ? s : fallback;
    }

    public static double? Dbl(this JsonElement e, string name)
    {
        if (e.Get(name) is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static bool Bool(this JsonElement e, string name) => e.Get(name) is { ValueKind: JsonValueKind.True };

    public static IEnumerable<JsonElement> Arr(this JsonElement e, string name) =>
        e.Get(name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    /// <summary>Follows a dotted path, e.g. "content.metadata.name".</summary>
    public static JsonElement? Path(this JsonElement e, string path)
    {
        JsonElement? cur = e;
        foreach (var part in path.Split('.'))
        {
            cur = cur?.Get(part);
            if (cur is null) return null;
        }
        return cur;
    }

    public static string? PathStr(this JsonElement e, string path) =>
        e.Path(path) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
}
