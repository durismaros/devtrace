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
            string text => DefuseFormula(text),
            _ => DefuseFormula(v.ToString() ?? ""),
        };
        return s.IndexOfAny(Special) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
    }

    static readonly char[] Special = { ',', '"', '\n', '\r' };

    /// <summary>
    /// Text cells come partly from token creators (names, descriptions). A leading =, +, -, @ or control character
    /// would make spreadsheet apps evaluate the cell as a formula, so such text is prefixed with an apostrophe.
    /// Numbers are formatted separately and never touched.
    /// </summary>
    internal static string DefuseFormula(string s) =>
        s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + s : s;

    public void Dispose() => _w.Dispose();
}
