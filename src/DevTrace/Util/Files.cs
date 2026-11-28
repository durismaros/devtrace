using System.Text.Json;

namespace DevTrace.Util;

/// <summary>File helpers for the on-disk cache: atomic writes and tolerant reads.</summary>
static class Files
{
    /// <summary>
    /// Writes through a temporary file and a rename, so an interrupted run never leaves a half-written file behind
    /// (the cache is resumable, and a truncated state file would otherwise break the next run).
    /// </summary>
    public static void WriteAllTextAtomic(string path, string contents)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".{Path.GetFileName(full)}.{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp");
        File.WriteAllText(tmp, contents);
        File.Move(tmp, full, overwrite: true);
    }

    public static void WriteJsonAtomic<T>(string path, T value) => WriteAllTextAtomic(path, JsonSerializer.Serialize(value, Json.Indented));

    /// <summary>Reads a JSON cache file; returns null when it is missing or unreadable (a warning is logged for the latter).</summary>
    public static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            Log.Warn($"Ignoring unreadable cache file {path} ({ex.Message}); it will be rebuilt.");
            return null;
        }
    }
}
