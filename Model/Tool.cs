namespace DevTrace.Model;

/// <summary>A wallet that paid the launcher fee wallet.</summary>
sealed record ToolPayer(string Wallet, int Payments, double Sol, int Launches, DateTimeOffset First, DateTimeOffset Last)
{
    /// <summary>Total paid below 0.001 SOL: dust/spam, not a user of the tool.</summary>
    public bool IsDust => Sol < 0.001;
}

/// <summary>Full-history trace of the launcher's fee wallet.</summary>
sealed class ToolTrace
{
    public required string FeeWallet { get; init; }
    public int TxCount { get; init; }
    public bool Complete { get; init; }
    public List<ToolPayer> Payers { get; init; } = new();
    public List<Transfer> Outflows { get; init; } = new();
    public Funding? Funding { get; init; }
    /// <summary>Fee money that reaches the dev again (directly or via one intermediate wallet).</summary>
    public List<FeeReturn> ReturnsToDev { get; set; } = new();

    public IEnumerable<ToolPayer> RealPayers => Payers.Where(p => !p.IsDust);
    public IEnumerable<ToolPayer> Launchers => RealPayers.Where(p => p.Launches > 0);

    /// <summary>Share of all launches through the tool made by its 5 biggest launchers (≥ 0.95: effectively one operator's tool).</summary>
    public double TopFiveShare
    {
        get
        {
            var launches = Launchers.Select(p => p.Launches).OrderByDescending(x => x).ToList();
            int total = launches.Sum();
            return total == 0 ? double.NaN : launches.Take(5).Sum() / (double)total;
        }
    }

    /// <summary>Few real launchers, or nearly all launches by five wallets: one operator's own tool, not a commercial launcher.</summary>
    public bool IsPrivate => Launchers.Count() <= 5 || TopFiveShare >= 0.95;
}

/// <summary>Launcher fees flowing back to the dev: fee wallet → <see cref="Via"/> → dev (Via is the fee wallet itself for direct payments).</summary>
sealed record FeeReturn(string Via, double FromFeeWalletSol, double ToDevSol);

enum PaymentKind { LauncherFee, BuyRouting, Other }

/// <summary>
/// A wallet the dev pays around its launches. <see cref="InCreateTx"/>: payments inside creation transactions;
/// <see cref="NearLaunch"/>: separate payments within seconds of a launch; <see cref="Total"/>: all payments.
/// </summary>
sealed record LaunchPaymentRecipient(string Address, PaymentKind Kind, int InCreateTx, int NearLaunch, int Total, double Sol, double MedianSol)
{
    public string KindName => Kind switch { PaymentKind.LauncherFee => "launcher fee", PaymentKind.BuyRouting => "dev-buy routing", _ => "other" };
}
