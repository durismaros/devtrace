using System.Text;
using DevTrace.Analysis;

namespace DevTrace.Report;

/// <summary>Link graph of the cluster: co-signatures, funding (with relays), transfers and launcher fee payments.</summary>
static class Graph
{
    sealed record Edge(string From, string To, string Label, string Kind);

    static (List<string> Nodes, List<Edge> Edges) Build(Investigation inv, HashSet<string> cluster, int maxEdges)
    {
        var edges = new List<Edge>();
        var nodes = new HashSet<string>(cluster);

        foreach (var p in inv.CoSigns.Pairs.Where(p => cluster.Contains(p.A) || cluster.Contains(p.B)))
        {
            edges.Add(new Edge(p.A, p.B, $"co-signed {p.Count}×", "cosign"));
            nodes.Add(p.A);
            nodes.Add(p.B);
        }

        // Funding chains of cluster wallets.
        foreach (var w in cluster)
            foreach (var f in inv.Funding.Chain(w, 3).Where(f => f.Funder is not null))
            {
                bool relay = inv.Sources.GetValueOrDefault(f.Wallet) is { } s && s.Relays.Contains(f.Funder!);
                edges.Add(new Edge(f.Funder!, f.Wallet, $"funds {f.Sol:0.##} SOL{(relay ? " (relay)" : "")}", "funding"));
                nodes.Add(f.Funder!);
            }

        // SOL/USD transfers: all between graph nodes, plus large ones with outside counterparties.
        var fundingPairs = edges.Where(e => e.Kind == "funding").Select(e => (e.From, e.To)).ToHashSet();
        var flows = inv.Flows().GroupBy(f => (f.From, f.To, f.Asset))
            .Select(g => (g.Key.From, g.Key.To, g.Key.Asset, N: g.Count(), Sum: g.Sum(f => f.Amount)))
            .OrderByDescending(x => x.Sum).ToList();
        foreach (var f in flows)
        {
            bool inside = nodes.Contains(f.From) && nodes.Contains(f.To);
            bool big = (nodes.Contains(f.From) || nodes.Contains(f.To)) && (f.Asset == "SOL" ? f.Sum >= 10 : f.Sum >= 1000);
            if (!inside && !big) continue;
            if (f.N == 1 && fundingPairs.Contains((f.From, f.To))) continue; // already drawn as the funding edge
            edges.Add(new Edge(f.From, f.To, $"{f.N}× {f.Sum:#,0.##} {f.Asset}", "transfer"));
            nodes.Add(f.From);
            nodes.Add(f.To);
        }

        foreach (var r in inv.ToolFeeRecipients.Take(3))
        {
            nodes.Add(r);
            foreach (var w in cluster.Where(w => w == inv.Dev || inv.Wallet(w)?.ToolFeePayments > 0))
                edges.Add(new Edge(w, r, "launcher fee", "fee"));
        }

        edges = edges.DistinctBy(e => (e.From, e.To, e.Kind)).Take(maxEdges).ToList();
        var used = edges.SelectMany(e => new[] { e.From, e.To }).Concat(cluster).Distinct().ToList();
        return (used, edges);
    }

    static string Label(Investigation inv, string a)
    {
        if (a == inv.Dev) return $"DEV\\n{Fmt.Short(a)}";
        string role = inv.ToolFeeRecipients.Contains(a) ? "launcher fee wallet" : RoleNames.Of(inv.Wallet(a)?.Role) is var r && r != "buyer" ? r : "";
        string name = Plain(inv.Labels.Get(a) ?? Fmt.Short(a));
        return role.Length > 0 ? $"{name}\\n{role}" : name;
    }

    /// <summary>Label text without characters that would break DOT or Mermaid syntax.</summary>
    static string Plain(string s) => new(s.Select(c => c is '"' or '\\' or '`' or '<' or '>' or '|' or '[' or ']' or '{' or '}' || char.IsControl(c) ? '\'' : c).ToArray());

    static string Color(Investigation inv, string a, HashSet<string> cluster) =>
        a == inv.Dev ? "#f4a3a3"
        : cluster.Contains(a) ? "#f9d5a7"
        : inv.ToolFeeRecipients.Contains(a) ? "#b8d8f8"
        : inv.Labels.IsExchange(a) ? "#d0d0d0"
        : "#ffffff";

    public static string Mermaid(Investigation inv, HashSet<string> cluster)
    {
        var (nodes, edges) = Build(inv, cluster, 45);
        var id = nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => $"n{x.i}");
        var sb = new StringBuilder("graph LR\n");
        foreach (var n in nodes) sb.AppendLine($"  {id[n]}[\"{Label(inv, n).Replace("\\n", "<br/>")}\"]");
        foreach (var e in edges)
            sb.AppendLine(e.Kind == "cosign" ? $"  {id[e.From]} <-.->|{e.Label}| {id[e.To]}" : $"  {id[e.From]} -->|{e.Label.Replace("|", "/")}| {id[e.To]}");
        foreach (var n in nodes.Where(n => Color(inv, n, cluster) != "#ffffff")) sb.AppendLine($"  style {id[n]} fill:{Color(inv, n, cluster)}");
        return sb.ToString().TrimEnd();
    }

    public static string Dot(Investigation inv, HashSet<string> cluster)
    {
        var (nodes, edges) = Build(inv, cluster, 2000);
        var sb = new StringBuilder("digraph cluster {\n  rankdir=LR;\n  node [shape=box, style=filled, fillcolor=white, fontname=Helvetica];\n");
        foreach (var n in nodes) sb.AppendLine($"  \"{n}\" [label=\"{Label(inv, n)}\", fillcolor=\"{Color(inv, n, cluster)}\"];");
        foreach (var e in edges)
        {
            string style = e.Kind switch { "funding" => "style=bold", "fee" => "style=dashed", "cosign" => "style=dotted, dir=both, color=red", _ => "style=solid" };
            sb.AppendLine($"  \"{e.From}\" -> \"{e.To}\" [label=\"{e.Label}\", {style}];");
        }
        return sb.Append("}\n").ToString();
    }
}
