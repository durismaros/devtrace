namespace DevTrace.Model;

/// <summary>Observed exchange rate: <see cref="SolPerToken"/> SOL for one unit of <see cref="Mint"/>.</summary>
sealed record PricePoint(string Mint, long Ts, double SolPerToken);

/// <summary>
/// One wallet's balance change of a launch token in one transaction (compact and valuation-independent).
/// Valued later, once quote prices are known.
/// </summary>
sealed record Leg(
    string Mint, string Wallet, bool Signer, double TokenDelta, double SolDelta, double FeePaidSol,
    Dictionary<string, double> OtherMints, List<(string To, double Sol)> Payments,
    string Signature, long Slot, int Index, DateTimeOffset Time,
    bool PureTransfer, string? Counterparty, bool OnAmm);

enum Side { Buy, Sell }

/// <summary>A valued buy or sell of a launch token.</summary>
sealed record Trade(Leg Leg, Side Side, double Tokens, double SolValue, double NetSol, string Quote)
{
    public string Wallet => Leg.Wallet;
    public string Mint => Leg.Mint;
    public DateTimeOffset Time => Leg.Time;
    public double PriceSol => Tokens > 0 ? SolValue / Tokens : 0;
}

/// <summary>Launch tokens moved between wallets without payment.</summary>
sealed record TokenMove(string Mint, string From, string To, double Tokens, string Signature, long Slot, int Index, DateTimeOffset Time);

/// <summary>Trading activity of a launch token in the downloaded window.</summary>
sealed class TokenMarket
{
    public List<Trade> Trades { get; } = new();
    public List<TokenMove> Moves { get; } = new();
    public int TxCount { get; set; }
    /// <summary>The download reached the end of the token's history, so the window is its whole life.</summary>
    public bool WindowComplete { get; set; }
    public bool Migrated { get; set; }
    /// <summary>Robust peak market cap: max of the median-filtered price series of meaningful trades, times supply.</summary>
    public double PeakMcapSol { get; set; }
    public DateTimeOffset? PeakTime { get; set; }
    public DateTimeOffset? LastTrade { get; set; }
    public int Unpriced { get; set; }
    /// <summary>
    /// SOL from sells of tokens the wallet never visibly bought or received (creator allocations on some launchpads,
    /// or acquisitions outside the window). Per wallet.
    /// </summary>
    public Dictionary<string, double> UnbackedSellSol { get; } = new();

    public IEnumerable<Trade> Buys => Trades.Where(t => t.Side == Side.Buy);
    public IEnumerable<Trade> Sells => Trades.Where(t => t.Side == Side.Sell);
}
