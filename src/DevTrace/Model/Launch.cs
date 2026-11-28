namespace DevTrace.Model;

/// <summary>A token created by the investigated wallet, with everything learned about it.</summary>
sealed class Launch
{
    public required string Mint { get; init; }
    public required string Signature { get; init; }
    public required long Slot { get; init; }
    public required int Index { get; init; }
    public required DateTimeOffset Time { get; init; }
    /// <summary>Program that created the mint (pump.fun, LaunchLab, ...), or "direct".</summary>
    public required string Launchpad { get; init; }
    public string CreateInstruction { get; init; } = "";

    // From the creation transaction
    public string? Name { get; set; }
    public string? Symbol { get; set; }
    public string? Uri { get; set; }
    public double DevBuyTokens { get; init; }
    /// <summary>Dev's full SOL change in the creation transaction (negative), all costs included.</summary>
    public double DevSolChange { get; init; }
    public double NetworkFeeSol { get; init; }
    public double PriorityFeeSol { get; init; }
    public long? ComputeUnitLimit { get; init; }
    public long? ComputeUnitPrice { get; init; }
    public double JitoTipSol { get; init; }
    /// <summary>Rent paid for accounts that still exist after the creation tx (mint, curve, token accounts).</summary>
    public double RentSol { get; init; }
    /// <summary>Top-level SOL payments by the dev in the creation tx, excluding Jito tips.</summary>
    public List<(string To, double Sol)> Payments { get; init; } = new();
    /// <summary>Signers besides the dev and the new mint keypair.</summary>
    public List<string> CoSigners { get; init; } = new();
    /// <summary>Other wallets that received the new token inside the creation transaction.</summary>
    public List<string> BundledInCreateTx { get; init; } = new();
    /// <summary>Non-plumbing top-level programs, in order: the transaction's "shape".</summary>
    public List<string> Programs { get; init; } = new();
    /// <summary>Other mints the dev's balance changed by in the creation tx (e.g. quote token bought on the fly).</summary>
    public Dictionary<string, double> OtherLegs { get; init; } = new();

    // Enrichment
    public TokenMeta? Meta { get; set; }
    public double Supply { get; set; } = 1_000_000_000;
    public TokenMarket? Market { get; set; }
    public string Quote { get; set; } = "SOL";

    /// <summary>SOL the dev put into its own launch buy: swap in the creation tx plus any routed buy payment.</summary>
    public double DevBuySol { get; set; }
    /// <summary>Dev-buy cost paid through a routing account (inside or next to the creation tx).</summary>
    public double RoutedBuySol { get; set; }

    // Dev's own result on this token (from its full history)
    public double DevSpentSol { get; set; }
    public double DevReceivedSol { get; set; }
    public int DevSells { get; set; }
    /// <summary>Routed buy payments made in separate transactions: a real cost that no trade record contains.</summary>
    public double DevRoutedOutsideTradesSol { get; set; }
    public double DevPnlSol => DevReceivedSol - DevSpentSol - DevRoutedOutsideTradesSol;

    public bool HasMarket => Market is not null;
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
    /// <summary>Post creation time decoded from the snowflake id.</summary>
    public DateTimeOffset? TweetTime => StatusId is { } id && id > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((id >> 22) + 1288834974657) : null;
}
