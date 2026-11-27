using System.Globalization;
using System.Text;

namespace DevTrace.Util;

static class Fmt
{
    public static string Dur(double seconds)
    {
        if (double.IsNaN(seconds)) return "n/a";
        double a = Math.Abs(seconds);
        string sign = seconds < 0 ? "-" : "";
        if (a < 90) return $"{sign}{a:0.#}s";
        if (a < 5400) return $"{sign}{a / 60:0.#}m";
        if (a < 172800) return $"{sign}{a / 3600:0.#}h";
        return $"{sign}{a / 86400:0.#}d";
    }

    public static string Pct(double v) => double.IsNaN(v) ? "n/a" : $"{v * 100:0.#}%";
    public static string Sol(double v) => double.IsNaN(v) ? "n/a" : $"{v:#,0.###} SOL";
    public static string SSol(double v) => double.IsNaN(v) ? "n/a" : $"{(v >= 0 ? "+" : "")}{v:#,0.###} SOL";
    public static string Usd(double v) => double.IsNaN(v) ? "n/a" : v >= 1e6 ? $"${v / 1e6:0.##}M" : v >= 1e3 ? $"${v / 1e3:0.#}K" : $"${v:0}";
    public static string Num(double v, string format = "0.##") => double.IsNaN(v) ? "n/a" : v.ToString(format, CultureInfo.InvariantCulture);
    public static string Short(string? address) => address is null ? "-" : address.Length > 12 ? $"{address[..4]}…{address[^4..]}" : address;
    public static string Time(DateTimeOffset? t) => t is { } v && v.ToUnixTimeSeconds() > 0 ? v.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'") : "unknown";
    public static string Date(DateTimeOffset? t) => t is { } v && v.ToUnixTimeSeconds() > 0 ? v.UtcDateTime.ToString("yyyy-MM-dd") : "unknown";

    /// <summary>Solscan link in Markdown, shortened label.</summary>
    public static string Acct(string? address, string? label = null) =>
        address is null ? "-" : $"[{label ?? Short(address)}](https://solscan.io/account/{address})";

    public static string Tx(string signature) => $"[{signature[..Math.Min(8, signature.Length)]}…](https://solscan.io/tx/{signature})";

    /// <summary>Escapes text for a Markdown table cell.</summary>
    public static string Cell(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '\r' or '\n') sb.Append(' ');
            else if (c is '|') sb.Append("\\|");
            else sb.Append(c);
        }
        var r = sb.ToString().Trim();
        return r.Length > 80 ? r[..77] + "…" : r;
    }
}
