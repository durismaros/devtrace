using DevTrace.Analysis;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Links()
    {
        md.H2("7. How the wallets are linked");
        var clusterSet = new HashSet<string>(_cluster.Select(w => w.Address)) { inv.Dev };

        md.H3("Common control (co-signed transactions)");
        var coSigns = inv.CoSigns.Pairs.Where(p => clusterSet.Contains(p.A) || clusterSet.Contains(p.B)).Take(25).ToList();
        md.Table(new[] { "Wallet", "Signed together with", " Transactions", "First", "Example" }, coSigns.Select(p => new[]
        {
            Name(p.A), Name(p.B), $"{p.Count:N0}", Fmt.Time(p.First), Fmt.Tx(p.Signature),
        }), "No co-signed transactions found between cluster wallets.");
        if (inv.CoSigns.Hubs.Count > 0)
            md.P($"_{inv.CoSigns.Hubs.Count} signer(s) co-sign with more than {CommonControl.HubPartners} wallets (relayers, bot fee payers) and are ignored._");

        md.H3("Funding");
        var fundRows = inv.Funding.Fundings.Where(kv => kv.Value?.Funder is not null && clusterSet.Contains(kv.Key))
            .OrderBy(kv => kv.Value!.Time).Select(kv =>
            {
                var src = inv.Sources.GetValueOrDefault(kv.Key);
                return new[]
                {
                    Name(kv.Key), RoleNames.Of(W(kv.Key)?.Role), Name(kv.Value!.Funder!), $"{kv.Value.Sol:0.###}", Fmt.Time(kv.Value.Time),
                    src is { ViaRelay: true, Source: { } s } ? $"{Name(s)} (via {string.Join(" → ", src.Relays.Select(Fmt.Short))})" : "",
                };
            });
        md.Table(new[] { "Wallet", "Role", "First funded by", " SOL", "When", "Real source (relays skipped)" }, fundRows, "No funding data.");

        var shared = inv.Sources.Values.Where(s => s.Source is not null).GroupBy(s => s.Source!)
            .Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(15).ToList();
        if (shared.Count > 0)
        {
            md.H3("Shared money sources");
            md.Table(new[] { "Source", "Kind", "Funded wallets" }, shared.Select(g => new[]
            {
                Name(g.Key), inv.Labels.IsExchange(g.Key) ? "exchange (no link)" : _confirmed.Contains(g.Key) ? "cluster wallet" : "",
                string.Join(", ", g.OrderBy(s => s.Wallet == inv.Dev ? 0 : 1).ThenBy(s => s.Wallet, StringComparer.Ordinal).Select(s => Name(s.Wallet) + (s.ViaRelay ? " (relay)" : ""))),
            }));
        }

        var internalFlows = inv.Flows().Where(f => clusterSet.Contains(f.From) && clusterSet.Contains(f.To))
            .GroupBy(f => (f.From, f.To, f.Asset)).OrderByDescending(g => g.Sum(f => f.Amount)).Take(25).ToList();
        md.H3("Transfers inside the cluster");
        md.Table(new[] { "From", "To", " Count", " Total", "Asset", "First", "Last" }, internalFlows.Select(g => new[]
        {
            Name(g.Key.From), Name(g.Key.To), $"{g.Count()}", $"{g.Sum(f => f.Amount):#,0.###}", g.Key.Asset, Fmt.Date(g.Min(f => f.Time)), Fmt.Date(g.Max(f => f.Time)),
        }), "None found in the downloaded histories.");

        foreach (var h in inv.Histories) MoneyFlows(h);

        md.H3("Graph");
        md.P("Co-signature, funding and transfer links of the cluster (full graph in `graph.dot`).");
        md.Line("```mermaid").Line(Graph.Mermaid(inv, clusterSet)).Line("```").Line();
    }

    void MoneyFlows(WalletHistory h)
    {
        var flows = h.Transfers.Where(t => t.IsPlainTransfer).ToList();
        if (flows.Count == 0) return;
        md.H3($"Money flows of {(h.Address == inv.Dev ? "the dev" : Fmt.Short(h.Address))}");
        md.P($"{h.TxCount:N0} transactions, {Fmt.Date(h.First)} – {Fmt.Date(h.Last)}. In: {Fmt.Sol(flows.Where(t => t.Incoming && t.Asset == "SOL").Sum(t => t.Amount))}, " +
             $"out: {Fmt.Sol(flows.Where(t => !t.Incoming && t.Asset == "SOL").Sum(t => t.Amount))}." +
             (flows.Any(t => t.Asset == "USD") ? $" Stablecoins in ${flows.Where(t => t.Incoming && t.Asset == "USD").Sum(t => t.Amount):#,0}, out ${flows.Where(t => !t.Incoming && t.Asset == "USD").Sum(t => t.Amount):#,0}." : ""));
        md.Table(new[] { "Direction", "Counterparty", "Role", " Count", " Total", "Asset", "First", "Last" },
            flows.GroupBy(t => (t.Incoming, t.Counterparty, t.Asset)).OrderByDescending(g => g.Sum(t => t.Amount)).Take(15).Select(g => new[]
            {
                g.Key.Incoming ? "in" : "out", Name(g.Key.Counterparty), RoleOf(g.Key.Counterparty), $"{g.Count()}",
                $"{g.Sum(t => t.Amount):#,0.###}", g.Key.Asset, Fmt.Date(g.Min(t => t.Time)), Fmt.Date(g.Max(t => t.Time)),
            }));
        var chunks = Stats.Levels(flows.Where(t => !t.Incoming && t.Asset == "SOL" && t.Amount >= 1).Select(t => t.Amount), 0.01, 3, 0.1);
        if (chunks.Count > 0) md.Bullet($"Repeated outgoing amounts: {string.Join(", ", chunks.Select(c => $"{c.Center:0.##} SOL ×{c.Count}"))} (fixed-size withdrawals or refills).");
    }
}
