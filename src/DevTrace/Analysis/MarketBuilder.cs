using DevTrace.Collect;
using DevTrace.Solana;

namespace DevTrace.Analysis;

/// <summary>Quote-token detection, pricing and the valued market of each launch token.</summary>
static class MarketBuilder
{
    /// <summary>Trades below this value do not set the peak price (dust trades print extreme prices).</summary>
    const double PeakMinTradeSol = 0.05;
    /// <summary>Trades of less than this share of the supply do not set the peak price.</summary>
    const double PeakMinSupplyShare = 1e-6;
    const int PeakFilterRadius = 2;
    const double Epsilon = 1e-9;

    /// <summary>Mints that are paid or received against launch tokens in many different launches: the curves' quote tokens.</summary>
    public static HashSet<string> DetectQuotes(IReadOnlyList<Launch> launches, TokenWindows windows)
    {
        var tracked = launches.Select(l => l.Mint).ToHashSet();
        var seenWith = new Dictionary<string, HashSet<string>>();
        void Note(string quote, string launchMint)
        {
            if (tracked.Contains(quote) || quote == Known.Wsol) return;
            if (!seenWith.TryGetValue(quote, out var set)) seenWith[quote] = set = new();
            set.Add(launchMint);
        }

        foreach (var (mint, window) in windows.ByMint)
            foreach (var leg in window.Legs)
                foreach (var (other, delta) in leg.OtherMints)
                    if (Math.Sign(delta) == -Math.Sign(leg.TokenDelta)) Note(other, mint);
        foreach (var l in launches)
            foreach (var other in l.OtherLegs.Keys) Note(other, l.Mint);

        int threshold = Math.Max(3, (int)(launches.Count * 0.02));
        return seenWith.Where(kv => kv.Value.Count >= threshold).Select(kv => kv.Key).ToHashSet();
    }

    /// <summary>Prices for every quote: observed swaps first, then the current DAS price or a --quote-price override.</summary>
    public static Pricing CreatePricing(IEnumerable<string> quotes, IReadOnlyDictionary<string, AssetInfo> assets, IEnumerable<PricePoint> points, Options opt)
    {
        var pricing = new Pricing();
        foreach (var q in quotes) pricing.Quotes.Add(q);

        double? solUsd = opt.SolUsd ?? assets.GetValueOrDefault(Known.Wsol)?.PriceUsd;
        foreach (var q in pricing.Quotes)
        {
            var a = assets.GetValueOrDefault(q);
            if (a?.Symbol is { Length: > 0 } sym) pricing.Symbols[q] = sym;
            if (Known.StableMints.Contains(q) && solUsd is > 0) pricing.SetFallback(q, 1 / solUsd.Value);
            else if (a?.PriceUsd is > 0 && solUsd is > 0) pricing.SetFallback(q, a.PriceUsd.Value / solUsd.Value);
        }
        foreach (var (mint, px) in opt.QuotePrices) { pricing.Quotes.Add(mint); pricing.SetFallback(mint, px); }

        pricing.AddPoints(points.Where(p => pricing.Quotes.Contains(p.Mint)));
        return pricing;
    }

    /// <summary>Values the token's window: trades, token moves, robust peak, migration and sells without visible backing.</summary>
    public static TokenMarket Build(Launch launch, TokenWindow? window, Pricing pricing)
    {
        var market = new TokenMarket { TxCount = window?.TxCount ?? 0, WindowComplete = window?.Complete ?? false };
        var balances = new Dictionary<string, double>();
        string? quote = null;

        foreach (var leg in window?.Legs ?? new())
        {
            if (leg.OnAmm) market.Migrated = true;
            var valued = pricing.Value(leg, out bool unpriced);
            if (unpriced) market.Unpriced++;

            switch (valued)
            {
                case TokenMove move:
                    market.Moves.Add(move);
                    Add(balances, move.From, -move.Tokens);
                    Add(balances, move.To, move.Tokens);
                    break;
                case Trade trade:
                    market.Trades.Add(trade);
                    market.LastTrade = trade.Time;
                    if (trade.Quote != "SOL") quote ??= trade.Quote;
                    if (trade.Side == Side.Buy) Add(balances, trade.Wallet, trade.Tokens);
                    else
                    {
                        double held = Math.Max(0, balances.GetValueOrDefault(trade.Wallet));
                        if (trade.Tokens > held * (1 + 1e-6) + Epsilon)
                        {
                            double share = (trade.Tokens - held) / trade.Tokens;
                            market.UnbackedSellSol[trade.Wallet] = market.UnbackedSellSol.GetValueOrDefault(trade.Wallet) + trade.SolValue * share;
                        }
                        balances[trade.Wallet] = Math.Max(0, held - trade.Tokens);
                    }
                    break;
                default:
                    // Unvalued acquisitions with an unknown quote are still paid for; free ones (claims, allocations) are not backing.
                    if (unpriced && leg.TokenDelta > 0) Add(balances, leg.Wallet, leg.TokenDelta);
                    else if (leg.TokenDelta < 0) Add(balances, leg.Wallet, leg.TokenDelta);
                    break;
            }
        }

        launch.Quote = quote ?? "SOL";
        (market.PeakMcapSol, market.PeakTime) = RobustPeak(market.Trades, launch.Supply);
        return market;
    }

    static void Add(Dictionary<string, double> balances, string wallet, double tokens) =>
        balances[wallet] = balances.GetValueOrDefault(wallet) + tokens;

    /// <summary>
    /// Peak market cap from meaningful trades only, after a 5-point median filter over the price series:
    /// a peak must be confirmed by most of its neighbouring trades, so one or two mispriced trades cannot set it.
    /// </summary>
    public static (double McapSol, DateTimeOffset? Time) RobustPeak(IReadOnlyList<Trade> trades, double supply)
    {
        var points = trades.Where(t => t.SolValue >= PeakMinTradeSol && t.Tokens >= supply * PeakMinSupplyShare).ToList();
        double best = 0;
        DateTimeOffset? at = null;
        for (int i = 0; i < points.Count; i++)
        {
            int lo = Math.Max(0, i - PeakFilterRadius), hi = Math.Min(points.Count - 1, i + PeakFilterRadius);
            double px = Stats.Median(points.Skip(lo).Take(hi - lo + 1).Select(t => t.PriceSol));
            if (px * supply > best) { best = px * supply; at = points[i].Time; }
        }
        return (best, at);
    }
}
