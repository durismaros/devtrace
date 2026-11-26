using System.Text;
using DevTrace.Analysis;
using DevTrace.Util;

namespace DevTrace.Report;

/// <summary>Link graph of the cluster: funding, transfers between wallets and launcher fee payments.</summary>
static class Graph
{
    sealed record Edge(string From, string To, string Label, string Kind);

    static (List<string> Nodes, List<Edge> Edges) Build(Investigation inv, HashSet<string> cluster, int maxEdges)
    {
        var edges = new List<Edge>();
        var nodes = new HashSet<string>(cluster);

        // Funding chains of cluster wallets.
        foreach (var w in cluster)
        {
            var cur = w;
            for (int depth = 0; depth < 3 && inv.Fundings.GetValueOrDefault(cur) is { Funder: { } f } fund; depth++)
            {
                edges.Add(new Edge(f, cur, $"funds {fund.Sol:0.##} SOL", "funding"));
                nodes.Add(f);
                cur = f;
            }
        }

        // SOL/USD transfers: all between graph nodes, plus large ones with outside counterparties.
        var fundingPairs = edges.Select(e => (e.From, e.To)).ToHashSet();
        var flows = inv.Flows().GroupBy(f => (f.From, f.To, f.Asset))
            .Select(g => (g.Key.From, g.Key.To, g.Key.Asset, N: g.Count(), Sum: g.Sum(f => f.Amount)))
            .OrderByDescending(x => x.Sum).ToList();
        foreach (var f in flows)
        {
            bool internalFlow = nodes.Contains(f.From) && nodes.Contains(f.To);
            bool big = (nodes.Contains(f.From) || nodes.Contains(f.To)) && (f.Asset == "SOL" ? f.Sum >= 10 : f.Sum >= 1000);
            if (!internalFlow && !big) continue;
            if (f.N == 1 && fundingPairs.Contains((f.From, f.To))) continue; // already drawn as the funding edge
            edges.Add(new Edge(f.From, f.To, $"{f.N}× {f.Sum:#,0.##} {f.Asset}", "transfer"));
            nodes.Add(f.From);
            nodes.Add(f.To);
        }

        foreach (var r in inv.ToolFeeRecipients)
        {
            nodes.Add(r);
            foreach (var w in cluster.Where(w => w == inv.Dev || inv.Wallets.GetValueOrDefault(w)?.ToolFeePayments > 0))
                edges.Add(new Edge(w, r, "launcher fee", "fee"));
        }

        edges = edges.DistinctBy(e => (e.From, e.To, e.Kind)).Take(maxEdges).ToList();
        var used = edges.SelectMany(e => new[] { e.From, e.To }).Concat(cluster).Distinct().ToList();
        return (used, edges);
    }

    static string Label(Investigation inv, string a)
    {
        string role = a == inv.Dev ? "DEV" : inv.Wallets.GetValueOrDefault(a)?.Role switch
        {
            Role.Operator => "operator", Role.LikelyOperator => "likely op.", Role.RecurringBot => "bot", _ => "",
        } ?? "";
        if (inv.ToolFeeRecipients.Contains(a)) role = "launcher fee wallet";
        string name = inv.Labels.TryGetValue(a, out var l) ? l : Fmt.Short(a);
        return (role.Length > 0 && a != inv.Dev ? $"{name}\\n{role}" : a == inv.Dev ? $"DEV\\n{Fmt.Short(a)}" : name).Replace("\"", "'");
    }

    public static string Mermaid(Investigation inv, HashSet<string> cluster)
    {
        var (nodes, edges) = Build(inv, cluster, 45);
        var id = nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => $"n{x.i}");
        var sb = new StringBuilder("graph LR\n");
        foreach (var n in nodes) sb.AppendLine($"  {id[n]}[\"{Label(inv, n).Replace("\\n", "<br/>")}\"]");
        foreach (var e in edges) sb.AppendLine($"  {id[e.From]} -->|{e.Label.Replace("|", "/")}| {id[e.To]}");
        foreach (var n in nodes.Where(cluster.Contains)) sb.AppendLine($"  style {id[n]} fill:#{(n == inv.Dev ? "f4a3a3" : "f9d5a7")}");
        return sb.ToString().TrimEnd();
    }

    public static string Dot(Investigation inv, HashSet<string> cluster)
    {
        var (nodes, edges) = Build(inv, cluster, 2000);
        var sb = new StringBuilder("digraph cluster {\n  rankdir=LR;\n  node [shape=box, style=filled, fillcolor=white, fontname=Helvetica];\n");
        foreach (var n in nodes)
        {
            string color = n == inv.Dev ? "#f4a3a3" : cluster.Contains(n) ? "#f9d5a7" : inv.ToolFeeRecipients.Contains(n) ? "#b8d8f8" : inv.IsExchange(n) ? "#d0d0d0" : "white";
            sb.AppendLine($"  \"{n}\" [label=\"{Label(inv, n)}\", fillcolor=\"{color}\"];");
        }
        foreach (var e in edges)
        {
            string style = e.Kind switch { "funding" => "bold", "fee" => "dashed", _ => "solid" };
            sb.AppendLine($"  \"{e.From}\" -> \"{e.To}\" [label=\"{e.Label}\", style={style}];");
        }
        return sb.Append("}\n").ToString();
    }
}
