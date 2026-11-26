using DevTrace.Util;

namespace DevTrace.Analysis;

/// <summary>
/// Builds a profile for every wallet that traded the dev's tokens and decides who belongs to the operator cluster.
/// "Hard" evidence is an on-chain link (co-signing, funding, transfers, shared launcher fee wallet);
/// behaviour alone (fast, fixed-size, profitable buys in many launches) only makes a wallet a likely operator.
/// </summary>
static class Classifier
{
    public static Dictionary<string, WalletProfile> Run(Investigation inv, List<Transfer> plainTransfers)
    {
        var profiles = new Dictionary<string, WalletProfile>();
        WalletProfile P(string a) => profiles.TryGetValue(a, out var p) ? p : profiles[a] = new WalletProfile { Address = a };
        P(inv.Dev).Role = Role.Dev;

        var launches = inv.Analyzed.Where(l => l.Market is not null).ToList();
        var movesBy = Index(launches.SelectMany(l => l.Market!.Moves), m => m.From, m => m.To);
        var transfersBy = Index(plainTransfers, t => t.Wallet, t => t.Counterparty);

        foreach (var l in launches)
        {
            var m = l.Market!;
            var devFirstSell = m.Sells.Where(t => t.Wallet == inv.Dev).Select(t => (DateTimeOffset?)t.Time).FirstOrDefault();
            var firstBuys = m.Buys.GroupBy(t => t.Wallet).Select(g => g.First()).OrderBy(t => t.Leg.Slot).ThenBy(t => t.Leg.Index).ToList();
            var rank = firstBuys.Select((t, i) => (t.Wallet, i + 1)).ToDictionary(x => x.Wallet, x => x.Item2);

            foreach (var g in m.Trades.GroupBy(t => t.Wallet))
            {
                var p = P(g.Key);
                p.TokensTraded.Add(l.Mint);
                var buys = g.Where(t => t.Side == Side.Buy).ToList();
                var sells = g.Where(t => t.Side == Side.Sell).ToList();
                if (buys.Count > 0)
                {
                    p.TokensBought.Add(l.Mint);
                    p.Buys += buys.Count;
                    p.BuySol += buys.Sum(t => t.SolValue);
                    p.BuySizes.AddRange(buys.Select(t => t.SolValue));
                    var first = buys[0];
                    p.SlotsAfterCreate.Add(first.Leg.Slot - l.Slot);
                    p.SecondsAfterCreate.Add((first.Time - l.Time).TotalSeconds);
                    if (rank.TryGetValue(g.Key, out var r)) p.BuyRank.Add(r);
                    if (buys.Any(t => t.Leg.Signature == l.Signature) && g.Key != inv.Dev) p.InCreateTx++;
                    if (first.Leg.Slot == l.Slot) p.SameSlot++;
                }
                p.Sells += sells.Count;
                p.SellSol += sells.Sum(t => t.SolValue);
                p.NetSol += g.Sum(t => t.NetSol);
                p.ToolFeePayments += g.Count(t => t.Leg.Payments.Any(x => inv.ToolFeeRecipients.Contains(x.To)));
                if (devFirstSell is { } ds && sells.Count > 0 && g.Key != inv.Dev) p.SellLagVsDev.Add((sells[0].Time - ds).TotalSeconds);
                var firstSeen = g.Min(t => t.Time);
                var lastSeen = g.Max(t => t.Time);
                if (p.FirstSeen is null || firstSeen < p.FirstSeen) p.FirstSeen = firstSeen;
                if (p.LastSeen is null || lastSeen > p.LastSeen) p.LastSeen = lastSeen;
            }
            foreach (var c in l.CoSigners) P(c).CoSigned++;
            foreach (var b in l.BundledInCreateTx.Where(b => profiles.GetValueOrDefault(b)?.TokensBought.Contains(l.Mint) != true)) P(b).InCreateTx++;
        }

        int n = Math.Max(1, launches.Count);
        foreach (var p in profiles.Values) p.ShareOfLaunches = p.TokensBought.Count / (double)n;
        foreach (var (addr, f) in inv.Fundings) if (profiles.TryGetValue(addr, out var p)) p.Funding = f;

        // A launcher fee wallet paid by many unrelated buyers is a public platform's fee (e.g. a trading terminal), not a private tool.
        int feePayers = profiles.Values.Count(p => p.Role != Role.Dev && p.ToolFeePayments >= 2);
        var ctx = new Context(inv, transfersBy, movesBy, PrivateTool: feePayers <= 15, FeePayers: feePayers,
            FunderFanout: inv.Fundings.Values.Where(f => f?.Funder is not null).GroupBy(f => f!.Funder!).ToDictionary(g => g.Key, g => g.Count()));

        // Iterate: a wallet linked to a confirmed operator becomes one, which can link further wallets.
        var cluster = new HashSet<string> { inv.Dev };
        for (int round = 0; round < 5; round++)
        {
            var clusterFunders = cluster.Select(w => inv.Fundings.GetValueOrDefault(w)?.Funder).OfType<string>()
                .Where(f => !inv.IsExchange(f)).ToHashSet();
            foreach (var p in profiles.Values.Where(p => p.Role != Role.Dev))
                Score(ctx, p, cluster, clusterFunders);
            var next = profiles.Values.Where(p => p.Role is Role.Dev or Role.Operator).Select(p => p.Address).ToHashSet();
            if (next.SetEquals(cluster)) break;
            cluster = next;
        }
        return profiles;
    }

    /// <summary>Funders that funded this many of the examined wallets are treated as hubs (exchanges, faucets), not links.</summary>
    const int HubFanout = 8;

    sealed record Context(Investigation Inv, Dictionary<string, List<Transfer>> TransfersBy, Dictionary<string, List<TokenMove>> MovesBy,
        bool PrivateTool, int FeePayers, Dictionary<string, int> FunderFanout);

    static Dictionary<string, List<T>> Index<T>(IEnumerable<T> items, Func<T, string> a, Func<T, string> b)
    {
        var map = new Dictionary<string, List<T>>();
        foreach (var item in items)
            foreach (var key in new[] { a(item), b(item) }.Distinct())
            {
                if (!map.TryGetValue(key, out var list)) map[key] = list = new();
                list.Add(item);
            }
        return map;
    }

    static void Score(Context ctx, WalletProfile p, HashSet<string> cluster, HashSet<string> clusterFunders)
    {
        var inv = ctx.Inv;
        var transfers = ctx.TransfersBy.GetValueOrDefault(p.Address) ?? new();
        var moves = ctx.MovesBy.GetValueOrDefault(p.Address) ?? new();
        p.Evidence.Clear();
        p.HardLink = false;
        int score = 0;
        void Hard(int points, string why) { score += points; p.HardLink = true; p.Evidence.Add(why); }
        void Soft(int points, string why) { score += points; p.Evidence.Add(why); }

        if (p.CoSigned > 0) Hard(3, $"co-signed {p.CoSigned} launch transaction(s) with the dev");
        if (p.InCreateTx > 0) Hard(3, $"bought inside {p.InCreateTx} creation transaction(s)");
        if (p.ToolFeePayments >= 2)
        {
            string why = $"paid the dev's launcher fee wallet ({string.Join(", ", inv.ToolFeeRecipients.Select(Fmt.Short))}) in {p.ToolFeePayments} trades";
            if (ctx.PrivateTool) Hard(3, why);
            else Soft(1, $"{why} (but {ctx.FeePayers} wallets pay it: a public platform fee, weak signal)");
        }

        if (p.Funding?.Funder is { } funder)
        {
            if (cluster.Contains(funder)) Hard(3, $"first funded by {inv.Name(funder)} ({p.Funding.Sol:0.###} SOL, {Fmt.Date(p.Funding.Time ?? default)})");
            else if (clusterFunders.Contains(funder) && !inv.IsExchange(funder))
            {
                if (ctx.FunderFanout.GetValueOrDefault(funder) >= HubFanout)
                    Soft(1, $"same first funder as the cluster: {inv.Name(funder)}, but it funded {ctx.FunderFanout[funder]} examined wallets (likely an exchange or hub)");
                else
                    Hard(2, $"same first funder as the cluster: {inv.Name(funder)}{(inv.IdentityAvailable ? "" : " (verify it is not an exchange)")}");
            }
        }
        var funded = cluster.Where(c => inv.Fundings.GetValueOrDefault(c)?.Funder == p.Address).ToList();
        if (funded.Count > 0) Hard(3, $"first funder of {string.Join(", ", funded.Select(inv.Name))}");

        var links = transfers.Where(t => (t.Wallet == p.Address && cluster.Contains(t.Counterparty)) || (t.Counterparty == p.Address && cluster.Contains(t.Wallet)))
            .GroupBy(t => t.Wallet == p.Address ? t.Counterparty : t.Wallet).ToList();
        if (links.Count > 0)
            Hard(3, "direct SOL transfers with " + string.Join(", ", links.Select(g => $"{inv.Name(g.Key)} ({g.Count()}×, {g.DistinctBy(t => t.Signature).Sum(t => t.Amount):0.##} {g.First().Asset})")));

        var tokenLinks = moves.Count(m => (m.From == p.Address && cluster.Contains(m.To)) || (m.To == p.Address && cluster.Contains(m.From)));
        p.TokenMovesWithCluster = tokenLinks;
        if (tokenLinks > 0) Hard(2, $"moved launch tokens to/from the cluster {tokenLinks}×");

        var slots = Stats.Of(p.SlotsAfterCreate);
        if (p.ShareOfLaunches >= 0.25 && slots.P50 <= 2) Soft(2, $"buys within {slots.P50:0} slot(s) of creation in {Fmt.Pct(p.ShareOfLaunches)} of launches");
        if (p.BuySizes.Count >= 8 && p.BuyCv < 0.08) Soft(1, $"fixed buy size ~{p.MedianBuy:0.###} SOL (variation {Fmt.Pct(p.BuyCv)})");
        var lag = Stats.Of(p.SellLagVsDev.Select(Math.Abs));
        if (lag.N >= 5 && lag.P50 <= 30) Soft(1, $"sells within {Fmt.Dur(lag.P50)} of the dev's first sell (median)");
        if (p.ShareOfLaunches >= 0.5) Soft(1, $"in {Fmt.Pct(p.ShareOfLaunches)} of launches");

        // Outside snipers also buy early and in fixed sizes, but they lose money to the dev; operators don't.
        if (!p.HardLink && p.NetSol < 0) score = Math.Min(score, 2);

        p.Score = score;
        p.Role = p.HardLink && score >= 3 ? Role.Operator
            : score >= 3 ? Role.LikelyOperator
            : p.TokensBought.Count >= 3 && p.ShareOfLaunches >= 0.05 ? Role.RecurringBot
            : Role.Buyer;
    }
}
