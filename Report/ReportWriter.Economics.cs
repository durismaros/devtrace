using DevTrace.Analysis;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Economics()
    {
        md.H2("9. Economics");
        var e = inv.Economics;

        md.H3("Dev wallet, whole history");
        var rows = new List<string[]>
        {
            new[] { $"Spent on its own launch buys ({e.Launches:N0} launches, incl. launch costs)", Fmt.Sol(e.DevSpent) },
        };
        if (e.RoutedOutsideTrades > 0) rows.Add(new[] { "Dev buys paid through the routing wallet in separate transactions", Fmt.Sol(e.RoutedOutsideTrades) });
        rows.Add(new[] { "Received from selling", Fmt.Sol(e.DevReceived) });
        rows.Add(new[] { "**Trading result on its launches**", $"**{Fmt.SSol(e.TradingResult)}**{Usd(e.TradingResult)}" });
        if (e.OtherTokensResult != 0) rows.Add(new[] { "Trading other tokens", Fmt.SSol(e.OtherTokensResult) });
        rows.Add(new[] { "Creator fees collected", Fmt.SSol(e.CreatorFees) });
        if (e.Rewards > 0) rows.Add(new[] { "Platform rewards / cashback received", Fmt.SSol(e.Rewards) });
        rows.Add(new[] { "**Total**", $"**{Fmt.SSol(e.Total)}**{Usd(e.Total)}" });
        rows.Add(new[] { "Launcher fees paid (included in spent)", Fmt.Sol(e.LauncherFees) });
        rows.Add(new[] { "Jito tips paid at launch (included in spent)", Fmt.Sol(e.JitoTips) });
        md.Table(new[] { "Item", " SOL" }, rows);

        if (e.Balance is { } b)
        {
            md.H3("Balance check");
            md.P("Current balance = transfers in + rewards + creator fees − transfers out + trading result. Solving for the trading result gives an independent check of the figure above.");
            md.Table(new[] { "Item", " SOL" }, new[]
            {
                new[] { $"Current balance ({Fmt.Time(b.At)})", Fmt.Sol(b.Sol) },
                new[] { "Transfers in (excl. rewards)", Fmt.Sol(e.TransfersIn) },
                new[] { "Transfers out (excl. routed dev buys)", Fmt.Sol(e.TransfersOut) },
                new[] { "**Implied trading result**", $"**{Fmt.SSol(e.ImpliedTradingResult!.Value)}**" },
                new[] { "Computed trading result (launches + other tokens)", Fmt.SSol(e.TradingResult + e.OtherTokensResult) },
                new[] { "Gap", Fmt.SSol(e.ReconciliationGap!.Value) },
            });
            md.P(e.HistoryComplete
                ? "A small gap is network fees, tips and rent outside trades, plus unsold tokens and stablecoins still held. A large gap means money moved in a way this tool does not see (e.g. program accounts, staking)."
                : "_The dev history is incomplete, so this check is not meaningful._");
        }

        md.H3("Inside the trading windows, by group");
        md.P($"Sums of each group's buys and sells in the downloaded windows. Only tokens whose whole life was downloaded ({e.CompleteTokens:N0} of {e.Tokens:N0}) give final results; " +
             "in the others, positions still open count as spent. \"Without unbacked\" removes sells of tokens the seller never visibly acquired.");
        if (e.RoutedOutsideTrades > 0)
            md.P($"The dev's window figures do not include the {Fmt.Sol(e.RoutedOutsideTrades)} of dev buys paid through the routing wallet in separate transactions; the whole-history table above does.");
        GroupTable($"Complete windows ({e.CompleteTokens:N0} tokens)", e.CompleteWindows);
        GroupTable($"All windows ({e.Tokens:N0} tokens)", e.AllWindows);

        if (e.SupportWallets > 0)
        {
            md.H3("Support wallets");
            md.Bullet($"{e.SupportWallets} support wallets lose {Fmt.Pct(e.SupportLossRate)} of what they buy on complete-data tokens.");
            md.Bullet($"Applied to all their window buys ({Fmt.Sol(e.SupportBuysAll)}): an estimated **{Fmt.Sol(e.EstimatedSupportLoss)}** spent propping up the dev's exits.");
            md.Bullet($"Refills they received from the rest of the cluster in the downloaded histories: {Fmt.Sol(e.SupportRefills)}." +
                      (e.SupportRefills > 0 && !double.IsNaN(e.EstimatedSupportLoss) ? $" Refills cover {Fmt.Pct(e.SupportRefills / Math.Max(1e-9, e.EstimatedSupportLoss))} of the estimated loss." : ""));
            md.P("The cluster's real profit is the dev's result minus what its support wallets lose.");
        }

        md.H3("By day");
        md.Table(new[] { "Date", " Launches", " Dev PnL", " Outside net (window)", " Median peak mcap" },
            _launches.GroupBy(l => l.Time.UtcDateTime.Date).OrderBy(g => g.Key).Select(g => new[]
            {
                g.Key.ToString("yyyy-MM-dd"), $"{g.Count()}", Fmt.SSol(g.Sum(l => l.DevPnlSol)),
                Fmt.SSol(g.Sum(l => l.Market!.Trades.Where(t => IsOutside(t.Wallet)).Sum(t => t.NetSol))), Fmt.Sol(Stats.Median(g.Select(l => l.Market!.PeakMcapSol))),
            }));
    }

    void GroupTable(string title, List<GroupNet> groups)
    {
        md.P($"**{title}**");
        md.Table(new[] { "Group", " Wallets", " Bought", " Sold", " Net", " Unbacked sells", " Net without unbacked" }, groups.Select(g => new[]
        {
            g.Group, $"{g.Wallets:N0}", Fmt.Sol(g.Bought), Fmt.Sol(g.Sold), Fmt.SSol(g.Net), Fmt.Sol(g.Unbacked), Fmt.SSol(g.BackedNet),
        }), "No trades.");
    }
}
