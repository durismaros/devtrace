using DevTrace.Collect;

namespace DevTrace.Analysis;

/// <summary>Everything the classifier looks at.</summary>
sealed record ClassifierInput(
    string Dev,
    IReadOnlyList<Launch> Launches,
    IReadOnlyList<Transfer> PlainTransfers,
    IReadOnlyDictionary<string, Funding?> Fundings,
    IReadOnlyDictionary<string, FundingSource> Sources,
    CommonControl CoSigns,
    IReadOnlySet<string> ToolFeeRecipients,
    bool? ToolIsPrivate,
    LabelBook Labels,
    Func<string, string> Name);

/// <summary>
/// Builds a profile for every wallet that traded the dev's tokens and decides who belongs to the operator cluster.
/// Hard evidence is an on-chain link (co-signature, funding, transfers, buying inside the creation transaction,
/// a private launcher's fee wallet); behaviour alone (fast, fixed-size, profitable buys in many launches) only makes
/// a wallet a likely operator. Linked wallets are then split by what they do: bundlers buy at creation,
/// support wallets buy after the dev starts selling.
/// </summary>
static class Classifier
{
    /// <summary>A funder of this many examined wallets is a hub (exchange, faucet), not a link.</summary>
    const int HubFanout = 8;
    /// <summary>Without a fee-wallet trace: a fee paid by more traders than this is a public platform fee.</summary>
    const int PublicFeePayers = 15;

    sealed record Context(
        ClassifierInput In,
        Dictionary<string, List<Transfer>> TransfersBy,
        Dictionary<string, List<TokenMove>> MovesBy,
        bool PrivateTool,
        int FeePayers,
        Dictionary<string, int> SourceFanout);

    public static Dictionary<string, WalletProfile> Run(ClassifierInput input)
    {
        var profiles = new Dictionary<string, WalletProfile>();
        WalletProfile P(string a) => profiles.TryGetValue(a, out var p) ? p : profiles[a] = new WalletProfile { Address = a };
        P(input.Dev).Role = Role.Dev;

        var launches = input.Launches.Where(l => l.Market is not null).ToList();
        foreach (var l in launches) Collect(l, input.Dev, input.ToolFeeRecipients, P, profiles);

        int n = Math.Max(1, launches.Count);
        foreach (var p in profiles.Values)
        {
            p.ShareOfLaunches = p.TokensBought.Count / (double)n;
            p.Funding = input.Fundings.GetValueOrDefault(p.Address);
            p.Source = input.Sources.GetValueOrDefault(p.Address);
        }

        int feePayers = profiles.Values.Count(p => p.Role != Role.Dev && p.ToolFeePayments >= 2);
        var ctx = new Context(
            input,
            Index(input.PlainTransfers, t => t.Wallet, t => t.Counterparty),
            Index(launches.SelectMany(l => l.Market!.Moves), m => m.From, m => m.To),
            PrivateTool: input.ToolIsPrivate ?? feePayers <= PublicFeePayers,
            FeePayers: feePayers,
            SourceFanout: input.Sources.Values.Where(s => s.Source is not null).GroupBy(s => s.Source!).ToDictionary(g => g.Key, g => g.Count()));

        // Iterate: a wallet linked to a confirmed member becomes one, which can link further wallets.
        var cluster = new HashSet<string> { input.Dev };
        for (int round = 0; round < 6; round++)
        {
            var clusterSources = cluster.Select(w => SourceOf(input, w)).OfType<string>().Where(s => !input.Labels.IsExchange(s)).ToHashSet();
            foreach (var p in profiles.Values.Where(p => p.Role != Role.Dev)) Score(ctx, p, cluster, clusterSources);
            var next = profiles.Values.Where(p => p.IsConfirmedCluster).Select(p => p.Address).ToHashSet();
            if (next.SetEquals(cluster)) break;
            cluster = next;
        }
        return profiles;
    }

    /// <summary>Per-token behaviour of every trading wallet.</summary>
    static void Collect(Launch l, string dev, IReadOnlySet<string> feeWallets, Func<string, WalletProfile> P, Dictionary<string, WalletProfile> profiles)
    {
        var m = l.Market!;
        var devFirstSell = m.Sells.FirstOrDefault(t => t.Wallet == dev);
        var firstBuys = m.Buys.GroupBy(t => t.Wallet).Select(g => g.First()).ToList();
        var rank = firstBuys.Select((t, i) => (t.Wallet, Rank: i + 1)).ToDictionary(x => x.Wallet, x => x.Rank);

        foreach (var g in m.Trades.GroupBy(t => t.Wallet))
        {
            var p = P(g.Key);
            p.TokensTraded.Add(l.Mint);
            var buys = g.Where(t => t.Side == Side.Buy).ToList();
            var sells = g.Where(t => t.Side == Side.Sell).ToList();
            if (buys.Count > 0)
            {
                var first = buys[0];
                p.TokensBought.Add(l.Mint);
                p.Buys += buys.Count;
                p.BuySol += buys.Sum(t => t.SolValue);
                p.BuySizes.AddRange(buys.Select(t => t.SolValue));
                p.SlotsAfterCreate.Add(first.Leg.Slot - l.Slot);
                p.SecondsAfterCreate.Add((first.Time - l.Time).TotalSeconds);
                if (rank.TryGetValue(g.Key, out var r)) p.BuyRank.Add(r);
                if (g.Key != dev && buys.Any(t => t.Leg.Signature == l.Signature)) p.InCreateTx++;
                if (first.Leg.Slot == l.Slot) p.SameSlot++;
                if (g.Key != dev && devFirstSell is not null)
                {
                    p.BuysComparedWithDev++;
                    if (After(first.Leg, devFirstSell.Leg)) p.BuysAfterDevSell++;
                }
            }
            p.Sells += sells.Count;
            p.SellSol += sells.Sum(t => t.SolValue);
            p.NetSol += g.Sum(t => t.NetSol);
            p.UnbackedSellSol += m.UnbackedSellSol.GetValueOrDefault(g.Key);
            p.ToolFeePayments += g.Count(t => t.Leg.Payments.Any(x => feeWallets.Contains(x.To)));
            if (devFirstSell is not null && sells.Count > 0 && g.Key != dev) p.SellLagVsDev.Add((sells[0].Time - devFirstSell.Time).TotalSeconds);
            var firstSeen = g.Min(t => t.Time);
            var lastSeen = g.Max(t => t.Time);
            if (p.FirstSeen is null || firstSeen < p.FirstSeen) p.FirstSeen = firstSeen;
            if (p.LastSeen is null || lastSeen > p.LastSeen) p.LastSeen = lastSeen;
        }
        foreach (var c in l.CoSigners) P(c).CoSignedLaunches++;
        foreach (var b in l.BundledInCreateTx.Where(b => profiles.GetValueOrDefault(b)?.TokensBought.Contains(l.Mint) != true)) P(b).InCreateTx++;
    }

    static bool After(Leg a, Leg b) => a.Slot > b.Slot || (a.Slot == b.Slot && a.Index > b.Index);

    static string? SourceOf(ClassifierInput input, string wallet) =>
        input.Sources.GetValueOrDefault(wallet)?.Source ?? input.Fundings.GetValueOrDefault(wallet)?.Funder;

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

    static void Score(Context ctx, WalletProfile p, HashSet<string> cluster, HashSet<string> clusterSources)
    {
        var input = ctx.In;
        var name = input.Name;
        p.Evidence.Clear();
        p.HardLink = false;
        int score = 0;
        void Hard(int points, string why) { score += points; p.HardLink = true; p.Evidence.Add(why); }
        void Soft(int points, string why) { score += points; p.Evidence.Add(why); }

        // Common control: the strongest evidence.
        var coSigned = input.CoSigns.Of(p.Address).Where(c => cluster.Contains(c.Other(p.Address))).ToList();
        if (coSigned.Count > 0)
            Hard(4, "co-signed transactions with " + string.Join(", ", coSigned.Select(c => $"{name(c.Other(p.Address))} ({c.Count}×)")) +
                    (p.CoSignedLaunches > 0 ? $", incl. {p.CoSignedLaunches} launch(es)" : ""));
        if (p.InCreateTx > 0) Hard(3, $"bought inside {p.InCreateTx} creation transaction(s)");
        if (p.ToolFeePayments >= 2)
        {
            string why = $"paid the dev's launcher fee wallet in {p.ToolFeePayments} trades";
            if (ctx.PrivateTool) Hard(3, why);
            else Soft(1, $"{why} (a shared launcher paid by {ctx.FeePayers} traders: weak signal)");
        }

        // Funding, with one-time relay wallets skipped.
        var funder = p.Funding?.Funder;
        var source = p.Source?.Source ?? funder;
        string via = p.Source is { ViaRelay: true } s ? $" via relay {string.Join(" → ", s.Relays.Select(name))}" : "";
        if (funder is not null && cluster.Contains(funder))
            Hard(3, $"first funded by {name(funder)} ({p.Funding!.Sol:0.###} SOL, {Fmt.Date(p.Funding.Time)})");
        else if (source is not null && cluster.Contains(source))
            Hard(3, $"funded by {name(source)}{via}");
        else if (source is not null && clusterSources.Contains(source) && !input.Labels.IsExchange(source))
        {
            int fanout = ctx.SourceFanout.GetValueOrDefault(source);
            if (fanout >= HubFanout)
                Soft(1, $"same money source as the cluster: {name(source)}{via}, but it funded {fanout} examined wallets (likely an exchange or hub)");
            else
                Hard(2, $"same money source as the cluster: {name(source)}{via}{(input.Labels.IdentityAvailable ? "" : " (verify it is not an exchange)")}");
        }
        else if (source is not null && input.Labels.IsExchange(source) && p.Source is { ViaRelay: true })
            Soft(0, $"funded from {name(source)}{via} (exchange withdrawal through a relay)");

        var funded = cluster.Where(c => input.Fundings.GetValueOrDefault(c)?.Funder == p.Address || input.Sources.GetValueOrDefault(c)?.Source == p.Address).ToList();
        if (funded.Count > 0) Hard(3, $"funded {string.Join(", ", funded.Select(name))}");

        var transfers = ctx.TransfersBy.GetValueOrDefault(p.Address) ?? new();
        var links = transfers.Where(t => (t.Wallet == p.Address && cluster.Contains(t.Counterparty)) || (t.Counterparty == p.Address && cluster.Contains(t.Wallet)))
            .GroupBy(t => t.Wallet == p.Address ? t.Counterparty : t.Wallet).ToList();
        if (links.Count > 0)
            Hard(3, "direct transfers with " + string.Join(", ", links.Select(g =>
            {
                var unique = g.DistinctBy(t => (t.Signature, t.Asset)).ToList();
                return $"{name(g.Key)} ({unique.Count}×, {unique.Sum(t => t.Amount):#,0.##} {unique[0].Asset})";
            })));

        var moves = ctx.MovesBy.GetValueOrDefault(p.Address) ?? new();
        p.TokenMovesWithCluster = moves.Count(m => (m.From == p.Address && cluster.Contains(m.To)) || (m.To == p.Address && cluster.Contains(m.From)));
        if (p.TokenMovesWithCluster > 0) Hard(2, $"moved launch tokens to/from the cluster {p.TokenMovesWithCluster}×");

        // Behaviour.
        var slots = Stats.Of(p.SlotsAfterCreate);
        if (p.ShareOfLaunches >= 0.25 && slots.P50 <= 2) Soft(2, $"buys within {slots.P50:0} slot(s) of creation in {Fmt.Pct(p.ShareOfLaunches)} of launches");
        if (p.BuySizes.Count >= 8 && p.BuyCv < 0.08) Soft(1, $"fixed buy size ~{p.MedianBuy:0.###} SOL (variation {Fmt.Pct(p.BuyCv)})");
        var lag = Stats.Of(p.SellLagVsDev.Select(Math.Abs));
        if (lag.N >= 5 && lag.P50 <= 30) Soft(1, $"sells within {Fmt.Dur(lag.P50)} of the dev's first sell (median)");
        if (p.ShareOfLaunches >= 0.5) Soft(1, $"in {Fmt.Pct(p.ShareOfLaunches)} of launches");
        if (p.TokensBought.Count >= 10 && p.ShareAfterDevSell >= 0.8) Soft(1, $"first buy comes after the dev started selling in {Fmt.Pct(p.ShareAfterDevSell)} of shared tokens");

        // Outside snipers also buy early and in fixed sizes, but they lose money to the dev; unlinked losers stay outsiders.
        if (!p.HardLink && p.NetSol < 0) score = Math.Min(score, 2);
        p.Score = score;
        p.Role = Assign(p, score);
    }

    static Role Assign(WalletProfile p, int score)
    {
        if (p.HardLink && score >= 3)
        {
            if (p.ShareOfLaunches >= 0.05 && Stats.Median(p.SlotsAfterCreate) <= 1) return Role.Bundler;
            if (p.TokensBought.Count >= 10 && p.ShareAfterDevSell >= 0.6) return Role.Support;
            return Role.Operator;
        }
        if (score >= 3) return Role.LikelyOperator;
        return p.TokensBought.Count >= 3 && p.ShareOfLaunches >= 0.05 ? Role.RecurringBot : Role.Buyer;
    }
}
