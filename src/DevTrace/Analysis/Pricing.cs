using DevTrace.Solana;

namespace DevTrace.Analysis;

/// <summary>Time series of observed prices; answers with the median of the nearest observations in time.</summary>
sealed class PriceSeries
{
    readonly List<(long Ts, double Px)> _points = new();
    bool _sorted = true;

    public int Count => _points.Count;

    public void Add(long ts, double px)
    {
        if (double.IsNaN(px) || px <= 0 || double.IsInfinity(px)) return;
        if (_points.Count > 0 && ts < _points[^1].Ts) _sorted = false;
        _points.Add((ts, px));
    }

    public double? At(long ts)
    {
        if (_points.Count == 0) return null;
        if (!_sorted) { _points.Sort((a, b) => a.Ts.CompareTo(b.Ts)); _sorted = true; }
        int i = _points.BinarySearch((ts, 0), Comparer<(long Ts, double Px)>.Create((a, b) => a.Ts.CompareTo(b.Ts)));
        if (i < 0) i = ~i;
        int lo = Math.Max(0, i - 4), hi = Math.Min(_points.Count, i + 4);
        return Stats.Median(_points.Skip(lo).Take(hi - lo).Select(p => p.Px));
    }
}

/// <summary>Values quote tokens (WSOL, stablecoins, PUMP or any other quote a launch trades against) in SOL.</summary>
sealed class Pricing
{
    readonly Dictionary<string, PriceSeries> _series = new();
    readonly Dictionary<string, double> _fallback = new();

    public HashSet<string> Quotes { get; } = new(Known.StableMints);
    public Dictionary<string, string> Symbols { get; } = new() { [Known.Usdc] = "USDC", [Known.Usdt] = "USDT", [Known.Usd1] = "USD1" };

    public void AddPoints(IEnumerable<PricePoint> points)
    {
        foreach (var p in points)
        {
            if (!_series.TryGetValue(p.Mint, out var s)) _series[p.Mint] = s = new PriceSeries();
            s.Add(p.Ts, p.SolPerToken);
        }
    }

    /// <summary>Price used when a mint has no observed swaps (current DAS price or a --quote-price override).</summary>
    public void SetFallback(string mint, double solPerToken)
    {
        if (solPerToken > 0 && !double.IsInfinity(solPerToken)) _fallback[mint] = solPerToken;
    }

    public int ObservedPoints(string mint) => _series.TryGetValue(mint, out var s) ? s.Count : 0;
    public bool HasFallback(string mint) => _fallback.ContainsKey(mint);

    public double? SolPer(string mint, DateTimeOffset time)
    {
        if (mint == Known.Wsol) return 1;
        if (_series.TryGetValue(mint, out var s) && s.Count >= 3 && s.At(time.ToUnixTimeSeconds()) is { } px) return px;
        return _fallback.TryGetValue(mint, out var f) ? f : null;
    }

    /// <summary>USD per SOL, from SOL↔USDC swaps seen in the data or the DAS price.</summary>
    public double UsdPerSol(DateTimeOffset time) => SolPer(Known.Usdc, time) is { } solPerUsd && solPerUsd > 0 ? 1 / solPerUsd : double.NaN;

    public string Symbol(string mint) => mint == Known.Wsol ? "SOL" : Symbols.TryGetValue(mint, out var s) ? s : Fmt.Short(mint);

    /// <summary>
    /// Values a leg. Returns a trade, a token move, or null (unpriced quote, multi-token swap or a burn).
    /// <paramref name="unpriced"/> is set when the leg looked like a trade but its quote could not be valued.
    /// </summary>
    public object? Value(Leg leg, out bool unpriced)
    {
        unpriced = false;
        if (leg.PureTransfer && leg.Counterparty is { } cp)
            return leg.TokenDelta < 0 ? new TokenMove(leg.Mint, leg.Wallet, cp, -leg.TokenDelta, leg.Signature, leg.Slot, leg.Index, leg.Time)
                                      : new TokenMove(leg.Mint, cp, leg.Wallet, leg.TokenDelta, leg.Signature, leg.Slot, leg.Index, leg.Time);

        double quoteValue = leg.SolDelta;
        string quote = "SOL";
        foreach (var (mint, delta) in leg.OtherMints)
        {
            if (!Quotes.Contains(mint)) return null; // another non-quote token moved too (multi-token swap)
            if (SolPer(mint, leg.Time) is not { } px) { unpriced = true; return null; }
            quoteValue += delta * px;
            if (Math.Abs(delta * px) > Math.Abs(leg.SolDelta)) quote = Symbol(mint);
        }

        // Swap value without network fee, tips and tool fees: what actually went into / came out of the market.
        double swap = quoteValue + leg.FeePaidSol + leg.Payments.Sum(p => p.Sol);
        if (leg.TokenDelta > 0 && swap < -1e-6) return new Trade(leg, Side.Buy, leg.TokenDelta, -swap, quoteValue, quote);
        if (leg.TokenDelta < 0 && swap > 1e-6) return new Trade(leg, Side.Sell, -leg.TokenDelta, swap, quoteValue, quote);
        return null;
    }
}
