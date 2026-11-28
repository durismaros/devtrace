using System.Text;

namespace DevTrace.Report;

/// <summary>Small Markdown builder.</summary>
sealed class Md
{
    readonly StringBuilder _sb = new();

    public Md H1(string s) => Line($"# {s}").Line();
    public Md H2(string s) => Line().Line($"## {s}").Line();
    public Md H3(string s) => Line().Line($"### {s}").Line();
    public Md P(string s) => Line(s).Line();
    public Md Bullet(string s) => Line($"- {s}");
    public Md Note(string s) => Line($"> {s}").Line();

    public Md Line(string s = "")
    {
        _sb.AppendLine(s);
        _lastBlank = s.Length == 0;
        return this;
    }

    bool _lastBlank = true;

    public Md Table(string[] headers, IEnumerable<string[]> rows, string? emptyText = null)
    {
        var list = rows.ToList();
        if (list.Count == 0)
        {
            if (emptyText is not null) P($"_{emptyText}_");
            return this;
        }
        if (!_lastBlank) Line();
        Line("| " + string.Join(" | ", headers) + " |");
        Line("|" + string.Join("|", headers.Select(h => h.StartsWith(' ') ? "--:" : "---")) + "|");
        foreach (var r in list) Line("| " + string.Join(" | ", r) + " |");
        return Line();
    }

    public override string ToString() => _sb.ToString();
}
