using System.Globalization;
using System.Text;

namespace DevTrace.Util;

/// <summary>Minimal RFC 4180 CSV writer.</summary>
sealed class Csv : IDisposable
{
    readonly StreamWriter _w;

    public Csv(string path, params string[] header)
    {
        _w = new StreamWriter(path, false, new UTF8Encoding(false));
        Row(header);
    }

    public void Row(params object?[] cells) => _w.WriteLine(string.Join(",", cells.Select(Escape)));

    static string Escape(object? v)
    {
        string s = v switch
        {
            null => "",
            double d when double.IsNaN(d) || double.IsInfinity(d) => "",
            double d => d.ToString("0.#########", CultureInfo.InvariantCulture),
            float f => f.ToString(CultureInfo.InvariantCulture),
            DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            bool b => b ? "1" : "0",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => v.ToString() ?? "",
        };
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }

    public void Dispose() => _w.Dispose();
}
