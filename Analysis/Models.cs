namespace DevTrace.Analysis;

/// <summary>A token created by the investigated wallet, with everything learned about it.</summary>
sealed class Launch
{
    public required string Mint { get; init; }
    public required string Signature { get; init; }
    public required long Slot { get; init; }
    public required int Index { get; init; }
    public required DateTimeOffset Time { get; init; }
    /// <summary>Program that created the mint (pump.fun, LaunchLab, ...).</summary>
    public required string Launchpad { get; init; }
    public string CreateInstruction { get; init; } = "";

    // From the creation transaction
    public string? Name { get; set; }
    public string? Symbol { get; set; }
    public string? Uri { get; set; }
    public double DevBuyTokens { get; init; }
    /// <summary>SOL the dev put into its own launch buy (positive), network fee excluded.</summary>
    public double DevBuySol { get; set; }
    /// <summary>Dev's full SOL change in the creation transaction (negative), all costs included.</summary>
    public double DevSolChange { get; init; }
    public double NetworkFeeSol { get; init; }
    public double PriorityFeeSol { get; init; }
    public long? ComputeUnitLimit { get; init; }
    public long? ComputeUnitPrice { get; init; }
    public double JitoTipSol { get; init; }
    /// <summary>Rent the dev paid for accounts that still exist after the creation tx (mint, curve, token accounts).</summary>
    public double RentSol { get; init; }
    /// <summary>Top-level SOL payments by the dev in the creation tx (not Jito): tool fees, relayer tips.</summary>
    public List<(string To, double Sol)> Payments { get; init; } = new();
    /// <summary>Signers besides the dev and the new mint keypair (wallets co-signing the launch).</summary>
    public List<string> CoSigners { get; init; } = new();
    /// <summary>Other wallets that received the new token inside the creation transaction (bundled buys).</summary>
    public List<string> BundledInCreateTx { get; init; } = new();
    /// <summary>Non-plumbing top-level programs, in order: the transaction's "shape".</summary>
    public List<string> Programs { get; init; } = new();
    /// <summary>Other mints the dev's balance changed by in the creation tx (e.g. quote token bought on the fly).</summary>
    public Dictionary<string, double> OtherLegs { get; init; } = new();

    // Enrichment
    public TokenMeta? Meta { get; set; }
    public double Supply { get; set; } = 1_000_000_000;
    public TokenMarket? Market { get; set; }
    public string? Quote { get; set; }

    // Dev's own result on this token (from the dev's history)
    public double DevSpentSol { get; set; }
    public double DevReceivedSol { get; set; }
    public int DevSells { get; set; }
    public double DevPnlSol => DevReceivedSol - DevSpentSol;
}

/// <summary>Off-chain + DAS metadata of a token.</summary>
sealed class TokenMeta
{
    public string? Name { get; set; }
    public string? Symbol { get; set; }
    public string? Uri { get; set; }
    public string? Description { get; set; }
    public string? Image { get; set; }
    public string? Twitter { get; set; }
    public string? Telegram { get; set; }
    public string? Website { get; set; }
    public string? CreatedOn { get; set; }
    public bool OffChainLoaded { get; set; }
    public string? OffChainError { get; set; }

    /// <summary>Parsed X/Twitter link (handle, status id, kind).</summary>
    public XLink? X { get; set; }
}

sealed record XLink(string Kind, string? Handle, long? StatusId)
{
    /// <summary>Tweet creation time decoded from the snowflake id.</summary>
    public DateTimeOffset? TweetTime => StatusId is { } id && id > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((id >> 22) + 1288834974657) : null;
}

/// <summary>
/// One wallet's balance change of a launch token in one transaction (compact, valuation-independent).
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
sealed record TokenMove(string Mint, string From, string To, double Tokens, string Signature, DateTimeOffset Time);

/// <summary>Trading activity of a launch token in the downloaded window.</summary>
sealed class TokenMarket
{
    public List<Trade> Trades { get; } = new();
    public List<TokenMove> Moves { get; } = new();
    public int TxCount { get; set; }
    public bool WindowComplete { get; set; }
    public bool Migrated { get; set; }
    public double PeakMcapSol { get; set; }
    public DateTimeOffset? PeakTime { get; set; }
    public DateTimeOffset? LastTrade { get; set; }
    public int Unpriced { get; set; }

    public IEnumerable<Trade> Buys => Trades.Where(t => t.Side == Side.Buy);
    public IEnumerable<Trade> Sells => Trades.Where(t => t.Side == Side.Sell);
}

/// <summary>A SOL / stablecoin movement between a wallet and a counterparty.</summary>
sealed record Transfer(string Wallet, string Counterparty, bool Incoming, double Amount, string Asset, string Kind, DateTimeOffset Time, string Signature)
{
    /// <summary>Kind: transfer, creator-fee, trade-payment, jito-tip.</summary>
    public bool IsPlainTransfer => Kind == "transfer";
}

/// <summary>A transfer seen from the sender's perspective, de-duplicated across histories.</summary>
sealed record Flow(string From, string To, double Amount, string Asset, DateTimeOffset Time, string Signature);

sealed record Funding(string Wallet, string? Funder, double Sol, DateTimeOffset? Time, string? Signature);

enum Role { Dev, Operator, LikelyOperator, RecurringBot, Buyer }

/// <summary>Aggregated behaviour of one wallet across all analysed launches.</summary>
sealed class WalletProfile
{
    public required string Address { get; init; }
    public Role Role { get; set; } = Role.Buyer;
    public int Score { get; set; }
    public List<string> Evidence { get; } = new();
    public bool HardLink { get; set; }

    public HashSet<string> TokensBought { get; } = new();
    public HashSet<string> TokensTraded { get; } = new();
    public int Buys { get; set; }
    public int Sells { get; set; }
    public double BuySol { get; set; }
    public double SellSol { get; set; }
    public double NetSol { get; set; }
    public List<double> BuySizes { get; } = new();
    public List<double> SlotsAfterCreate { get; } = new();
    public List<double> SecondsAfterCreate { get; } = new();
    public List<double> BuyRank { get; } = new();
    public int InCreateTx { get; set; }
    public int SameSlot { get; set; }
    public int CoSigned { get; set; }
    public int ToolFeePayments { get; set; }
    public List<double> SellLagVsDev { get; } = new();
    public int TokenMovesWithCluster { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastSeen { get; set; }
    public Funding? Funding { get; set; }
    public double ShareOfLaunches { get; set; }
    public string? Identity { get; set; }

    public bool IsCluster => Role is Role.Dev or Role.Operator or Role.LikelyOperator;
    public double MedianBuy => Util.Stats.Median(BuySizes);
    public double BuyCv => Util.Stats.Of(BuySizes).Cv;
}
