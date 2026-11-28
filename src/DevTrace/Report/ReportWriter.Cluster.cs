using DevTrace.Analysis;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Cluster()
    {
        md.H2("6. Buyers: the operator cluster vs. everyone else");
        md.P("A wallet belongs to the cluster when an on-chain link ties it to the dev or another member: a co-signed transaction (strongest: one party holds both keys), " +
             "funding (one-time relay wallets are skipped), direct transfers, token transfers, buying inside the creation transaction or paying a private launcher's fee wallet. " +
             "Linked wallets are split by behaviour: **bundlers** buy in the creation slot, **support** wallets buy after the dev has started selling (they absorb its exit), " +
             "**operators** do something else. **Likely operators** match by behaviour only. **Recurring bots** buy many launches without any link and usually lose money: " +
             "they are the outside sniper/copy bots the scheme feeds on.");

        md.Table(new[] { "Wallet", "Role", " Score", " Launches", " Median buy", " Slots after create", " After dev sell", " Net SOL", "Money source", "Evidence" },
            new[] { W(inv.Dev) }.OfType<WalletProfile>().Concat(_cluster).Take(50).Select(w => new[]
            {
                Name(w.Address), RoleNames.Of(w.Role), w.Role == Role.Dev ? "" : $"{w.Score}", $"{w.TokensBought.Count:N0} ({Fmt.Pct(w.ShareOfLaunches)})",
                Fmt.Num(w.MedianBuy, "0.###"), Fmt.Num(Stats.Median(w.SlotsAfterCreate), "0.#"), Fmt.Pct(w.ShareAfterDevSell), Fmt.SSol(w.NetSol),
                SourceCell(w), Fmt.Cell(string.Join("; ", w.Evidence)),
            }), "No cluster wallets found besides the dev.");

        if (_launches.Count > 0)
        {
            var clusterSet = new HashSet<string>(_cluster.Select(w => w.Address)) { inv.Dev };
            var early = _launches.SelectMany(l => l.Market!.Buys.GroupBy(t => t.Wallet).Select(g => g.First()).Take(5)).ToList();
            double clusterVol = _launches.Sum(l => l.Market!.Buys.Where(t => clusterSet.Contains(t.Wallet)).Sum(t => t.SolValue));
            double totalVol = _launches.Sum(l => l.Market!.Buys.Sum(t => t.SolValue));
            md.Bullet($"First 5 buyers of each token: {Share(early.Count(t => clusterSet.Contains(t.Wallet)), early.Count)} are the dev/cluster, {Share(early.Count(t => W(t.Wallet)?.Role == Role.RecurringBot), early.Count)} recurring bots.");
            md.Bullet($"Share of all buy volume in the windows: cluster {Fmt.Pct(clusterVol / Math.Max(1e-9, totalVol))}, outsiders {Fmt.Pct(1 - clusterVol / Math.Max(1e-9, totalVol))}.");
            Anatomy();
        }

        var bots = inv.Wallets.Values.Where(w => w.Role == Role.RecurringBot).OrderByDescending(w => w.TokensBought.Count).Take(20).ToList();
        md.H3("Recurring outside buyers (sniper / copy bots)");
        md.Table(new[] { "Wallet", " Launches", " Median buy", " Slots after create", " Net SOL", "Money source" },
            bots.Select(w => new[]
            {
                Name(w.Address), $"{w.TokensBought.Count:N0} ({Fmt.Pct(w.ShareOfLaunches)})", Fmt.Num(w.MedianBuy, "0.###"), Fmt.Num(Stats.Median(w.SlotsAfterCreate), "0.#"),
                Fmt.SSol(w.NetSol), SourceCell(w),
            }), "None.");
    }

    void Anatomy()
    {
        var example = _launches.OrderByDescending(l => l.Time).FirstOrDefault(l => l.Market!.Trades.Count >= 5 && l.Market.Trades.Any(t => W(t.Wallet)?.Role is Role.Bundler or Role.Support))
                      ?? _launches.OrderByDescending(l => l.Time).FirstOrDefault(l => l.Market!.Trades.Count >= 5);
        if (example is null) return;
        md.H3($"Anatomy of a launch: {Fmt.Cell(example.Name)} ({Fmt.Cell(example.Symbol)}), {Fmt.Time(example.Time)}");
        md.Table(new[] { "+Time", " Slot", "Wallet", "Role", "Side", " SOL", "Tx" },
            example.Market!.Trades.Take(30).Select(t => new[]
            {
                Fmt.Dur((t.Time - example.Time).TotalSeconds), $"+{t.Leg.Slot - example.Slot}", Name(t.Wallet), RoleNames.Of(W(t.Wallet)?.Role),
                t.Side.ToString().ToLowerInvariant(), $"{t.SolValue:0.###}", Fmt.Tx(t.Leg.Signature),
            }));
    }

    string SourceCell(WalletProfile w)
    {
        if (w.Funding?.Funder is not { } funder) return "";
        if (w.Source is { ViaRelay: true, Source: { } s }) return $"{Name(s)} (via {w.Source.Relays.Count} relay{(w.Source.Relays.Count > 1 ? "s" : "")})";
        return Name(funder);
    }
}
