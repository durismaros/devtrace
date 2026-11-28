namespace DevTrace.Model;

/// <summary>A SOL / stablecoin movement between a wallet and a counterparty, seen from the wallet's history.</summary>
sealed record Transfer(string Wallet, string Counterparty, bool Incoming, double Amount, string Asset, string Kind, DateTimeOffset Time, string Signature)
{
    /// <summary>Kind: transfer, creator-fee, trade-payment, jito-tip.</summary>
    public bool IsPlainTransfer => Kind == "transfer";
}

/// <summary>A transfer from sender to receiver, de-duplicated across histories.</summary>
sealed record Flow(string From, string To, double Amount, string Asset, DateTimeOffset Time, string Signature);

/// <summary>First incoming SOL transfer of a wallet.</summary>
sealed record Funding(string Wallet, string? Funder, double Sol, DateTimeOffset? Time, string? Signature);

/// <summary>Where a wallet's money really came from, after skipping one-time relay wallets.</summary>
sealed record FundingSource(string Wallet, string? Source, IReadOnlyList<string> Relays)
{
    public bool ViaRelay => Relays.Count > 0;
}

/// <summary>Two wallets that signed one transaction (A &lt; B, ordinal).</summary>
sealed record CoSignObs(string A, string B, string Signature, DateTimeOffset Time);

/// <summary>Two wallets that signed the same transaction(s): whoever signed holds both keys.</summary>
sealed record CoSign(string A, string B, int Count, string Signature, DateTimeOffset First)
{
    public string Other(string wallet) => wallet == A ? B : A;
}

enum Role
{
    Dev,
    /// <summary>Linked wallet that buys in the creation slot(s).</summary>
    Bundler,
    /// <summary>Linked wallet that buys after the dev starts selling (absorbs the dev's exit).</summary>
    Support,
    /// <summary>Linked wallet with another pattern.</summary>
    Operator,
    /// <summary>Behaviour fits, no on-chain link.</summary>
    LikelyOperator,
    /// <summary>Buys many launches, no link: outside sniper / copy bot.</summary>
    RecurringBot,
    Buyer,
}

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
    /// <summary>Sell proceeds for tokens the wallet never visibly bought or received in the window.</summary>
    public double UnbackedSellSol { get; set; }
    public List<double> BuySizes { get; } = new();
    public List<double> SlotsAfterCreate { get; } = new();
    public List<double> SecondsAfterCreate { get; } = new();
    public List<double> BuyRank { get; } = new();
    /// <summary>Tokens where the wallet's first buy came after the dev's first sell.</summary>
    public int BuysAfterDevSell { get; set; }
    /// <summary>Tokens where both the dev sold and this wallet bought (denominator for <see cref="BuysAfterDevSell"/>).</summary>
    public int BuysComparedWithDev { get; set; }
    public int InCreateTx { get; set; }
    public int SameSlot { get; set; }
    public int CoSignedLaunches { get; set; }
    public int ToolFeePayments { get; set; }
    public List<double> SellLagVsDev { get; } = new();
    public int TokenMovesWithCluster { get; set; }
    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastSeen { get; set; }
    public Funding? Funding { get; set; }
    public FundingSource? Source { get; set; }
    public double ShareOfLaunches { get; set; }

    public bool IsCluster => Role is Role.Dev or Role.Bundler or Role.Support or Role.Operator or Role.LikelyOperator;
    public bool IsConfirmedCluster => Role is Role.Dev or Role.Bundler or Role.Support or Role.Operator;
    public double MedianBuy => Stats.Median(BuySizes);
    public double BuyCv => Stats.Of(BuySizes).Cv;
    public double ShareAfterDevSell => BuysComparedWithDev == 0 ? double.NaN : BuysAfterDevSell / (double)BuysComparedWithDev;
}

static class RoleNames
{
    public static string Of(Role? r) => r switch
    {
        null => "",
        Role.Dev => "dev",
        Role.Bundler => "bundler",
        Role.Support => "support",
        Role.Operator => "operator",
        Role.LikelyOperator => "likely operator",
        Role.RecurringBot => "recurring bot",
        _ => "buyer",
    };

    /// <summary>Plural group name used in economics tables.</summary>
    public static string Group(Role r) => r switch
    {
        Role.Dev => "Dev",
        Role.Bundler => "Bundlers",
        Role.Support => "Support wallets",
        Role.Operator => "Other operators",
        Role.LikelyOperator => "Likely operators (unconfirmed)",
        Role.RecurringBot => "Recurring bots",
        _ => "Buyers",
    };
}
