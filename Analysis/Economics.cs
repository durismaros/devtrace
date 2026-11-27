using DevTrace.Collect;

namespace DevTrace.Analysis;

/// <summary>Buys and sells of one group of wallets inside the downloaded trading windows.</summary>
sealed record GroupNet(string Group, int Wallets, double Bought, double Sold, double Unbacked)
{
    public double Net => Sold - Bought;
    /// <summary>Net without proceeds from tokens never visibly acquired (creator allocations, pre-window buys).</summary>
    public double BackedNet => Net - Unbacked;
}

/// <summary>Where the money comes from and where it goes, at three levels of certainty.</summary>
sealed class EconomicsResult
{
    // The dev wallet, full history, all launches.
    public int Launches { get; init; }
    public double DevSpent { get; init; }
    public double DevReceived { get; init; }
    public double RoutedOutsideTrades { get; init; }
    public double TradingResult { get; init; }
    public double OtherTokensResult { get; init; }
    public double CreatorFees { get; init; }
    public double Rewards { get; init; }
    public double LauncherFees { get; init; }
    public double JitoTips { get; init; }
    public double Total => TradingResult + OtherTokensResult + CreatorFees + Rewards;

    // Balance reconciliation: what the balance says the trading result must have been.
    public bool HistoryComplete { get; init; }
    public Balance? Balance { get; init; }
    public double TransfersIn { get; init; }
    public double TransfersOut { get; init; }
    public double? ImpliedTradingResult => Balance is { } b ? b.Sol + TransfersOut - TransfersIn - Rewards - CreatorFees : null;
    public double? ReconciliationGap => ImpliedTradingResult - (TradingResult + OtherTokensResult);

    // Trading windows, by group.
    public int Tokens { get; init; }
    public int CompleteTokens { get; init; }
    public List<GroupNet> AllWindows { get; init; } = new();
    public List<GroupNet> CompleteWindows { get; init; } = new();

    // Support wallets.
    public int SupportWallets { get; init; }
    /// <summary>Share of their buys that support wallets lose, measured on tokens with complete windows.</summary>
    public double SupportLossRate { get; init; } = double.NaN;
    public double SupportBuysAll { get; init; }
    public double EstimatedSupportLoss => double.IsNaN(SupportLossRate) ? double.NaN : SupportLossRate * SupportBuysAll;
    /// <summary>SOL the rest of the cluster sent to support wallets (seen in downloaded histories).</summary>
    public double SupportRefills { get; init; }
}

static class Economics
{
    public const string Outside = "Outside wallets";

    public static EconomicsResult Compute(Investigation inv)
    {
        var dev = inv.DevHistory;
        var plain = dev.Transfers.Where(t => t.IsPlainTransfer && t.Asset == "SOL").ToList();
        var routers = inv.PaymentRecipients.Where(r => r.Kind == PaymentKind.BuyRouting).Select(r => r.Address).ToHashSet();
        double routedOutside = inv.AllLaunches.Sum(l => l.DevRoutedOutsideTradesSol);

        var analysed = inv.Analyzed.Where(l => l.Market is not null).ToList();
        var complete = analysed.Where(l => l.Market!.WindowComplete).ToList();
        var support = inv.Wallets.Values.Where(w => w.Role == Role.Support).Select(w => w.Address).ToHashSet();
        var completeGroups = Groups(inv, complete);
        var supportComplete = completeGroups.FirstOrDefault(g => g.Group == RoleNames.Group(Role.Support));
        var allGroups = Groups(inv, analysed);

        var sources = new HashSet<string>(inv.Wallets.Values.Where(w => w.IsConfirmedCluster && w.Role != Role.Support).Select(w => w.Address)) { inv.Dev };

        return new EconomicsResult
        {
            Launches = inv.AllLaunches.Count,
            DevSpent = inv.AllLaunches.Sum(l => l.DevSpentSol),
            DevReceived = inv.AllLaunches.Sum(l => l.DevReceivedSol),
            RoutedOutsideTrades = routedOutside,
            TradingResult = inv.AllLaunches.Sum(l => l.DevPnlSol),
            OtherTokensResult = inv.DevOtherTrades.Sum(t => t.NetSol),
            CreatorFees = dev.Transfers.Where(t => t.Kind == "creator-fee").Sum(t => t.Amount),
            Rewards = plain.Where(t => t.Incoming && inv.Labels.IsRewards(t.Counterparty)).Sum(t => t.Amount),
            LauncherFees = inv.AllLaunches.Sum(l => l.Payments.Where(p => inv.ToolFeeRecipients.Contains(p.To)).Sum(p => p.Sol)),
            JitoTips = inv.AllLaunches.Sum(l => l.JitoTipSol),

            HistoryComplete = dev.Complete,
            Balance = inv.Balances.GetValueOrDefault(inv.Dev),
            TransfersIn = plain.Where(t => t.Incoming && !inv.Labels.IsRewards(t.Counterparty)).Sum(t => t.Amount),
            // Routed dev buys are already in the trading result.
            TransfersOut = plain.Where(t => !t.Incoming).Sum(t => t.Amount) - routedOutside,

            Tokens = analysed.Count,
            CompleteTokens = complete.Count,
            AllWindows = allGroups,
            CompleteWindows = completeGroups,

            SupportWallets = support.Count,
            SupportLossRate = supportComplete is { Bought: > 0 } s ? -s.BackedNet / s.Bought : double.NaN,
            SupportBuysAll = allGroups.FirstOrDefault(g => g.Group == RoleNames.Group(Role.Support))?.Bought ?? 0,
            SupportRefills = inv.Flows().Where(f => f.Asset == "SOL" && support.Contains(f.To) && sources.Contains(f.From)).Sum(f => f.Amount),
        };
    }

    /// <summary>Window buys and sells per role group, in report order.</summary>
    public static List<GroupNet> Groups(Investigation inv, IEnumerable<Launch> launches)
    {
        var acc = new Dictionary<string, Acc>();
        Acc Get(string wallet) { var k = GroupOf(inv, wallet); return acc.TryGetValue(k, out var a) ? a : acc[k] = new Acc(); }
        foreach (var l in launches)
        {
            foreach (var t in l.Market!.Trades)
            {
                var a = Get(t.Wallet);
                a.Wallets.Add(t.Wallet);
                if (t.Side == Side.Buy) a.Bought += -t.NetSol; else a.Sold += t.NetSol;
            }
            foreach (var (wallet, sol) in l.Market.UnbackedSellSol) Get(wallet).Unbacked += sol;
        }
        return Order.Where(acc.ContainsKey).Select(k => new GroupNet(k, acc[k].Wallets.Count, acc[k].Bought, acc[k].Sold, acc[k].Unbacked)).ToList();
    }

    sealed class Acc
    {
        public HashSet<string> Wallets { get; } = new();
        public double Bought, Sold, Unbacked;
    }

    static readonly string[] Order =
    {
        RoleNames.Group(Role.Dev), RoleNames.Group(Role.Bundler), RoleNames.Group(Role.Support), RoleNames.Group(Role.Operator),
        RoleNames.Group(Role.LikelyOperator), Outside,
    };

    static string GroupOf(Investigation inv, string wallet) => inv.Wallet(wallet)?.Role is { } r && r is not (Role.RecurringBot or Role.Buyer) ? RoleNames.Group(r) : Outside;
}
