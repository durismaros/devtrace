using DevTrace.Analysis;
using DevTrace.Solana;
using DevTrace.Util;

namespace DevTrace.Report;

/// <summary>Raw tables for spreadsheets and further analysis.</summary>
static class CsvExport
{
    public static void WriteAll(Investigation inv, string dir)
    {
        Directory.CreateDirectory(dir);

        using (var c = new Csv(Path.Combine(dir, "launches.csv"), "time_utc", "mint", "name", "symbol", "launchpad", "instruction", "quote", "dev_buy_sol", "dev_spent_sol", "dev_received_sol",
                   "dev_pnl_sol", "dev_sells", "network_fee", "jito_tip", "payments", "co_signers", "x_kind", "x_handle", "tweet_time_utc", "telegram", "website", "created_on", "description",
                   "image", "uri", "window_tx", "window_complete", "trades", "unique_buyers", "outside_buy_sol", "peak_mcap_sol", "migrated", "signature"))
        {
            foreach (var l in inv.AllLaunches)
            {
                var m = l.Market;
                c.Row(l.Time, l.Mint, l.Name, l.Symbol, Known.ProgramName(l.Launchpad), l.CreateInstruction, l.Quote, l.DevBuySol, m is null ? null : l.DevSpentSol, m is null ? null : l.DevReceivedSol,
                    m is null ? null : l.DevPnlSol, m is null ? null : l.DevSells, l.NetworkFeeSol, l.JitoTipSol, string.Join(" ", l.Payments.Select(p => $"{p.To}:{p.Sol:0.#####}")),
                    string.Join(" ", l.CoSigners), l.Meta?.X?.Kind, l.Meta?.X?.Handle, l.Meta?.X?.TweetTime, l.Meta?.Telegram, l.Meta?.Website, l.Meta?.CreatedOn, l.Meta?.Description,
                    l.Meta?.Image, l.Uri, m?.TxCount, m?.WindowComplete, m?.Trades.Count, m?.Buys.Select(t => t.Wallet).Distinct().Count(),
                    m?.Buys.Where(t => inv.Wallets.GetValueOrDefault(t.Wallet) is not { IsCluster: true }).Sum(t => t.SolValue), m?.PeakMcapSol, m?.Migrated, l.Signature);
            }
        }

        var roles = inv.Wallets;
        string Role(string w) => roles.GetValueOrDefault(w)?.Role.ToString() ?? "Buyer";
        using (var c = new Csv(Path.Combine(dir, "trades.csv"), "time_utc", "mint", "symbol", "wallet", "role", "side", "tokens", "sol_value", "net_sol", "quote", "slot", "slots_after_create",
                   "seconds_after_create", "in_create_tx", "payments", "signature"))
        {
            foreach (var l in inv.Analyzed.Where(l => l.Market is not null))
                foreach (var t in l.Market!.Trades)
                    c.Row(t.Time, l.Mint, l.Symbol, t.Wallet, Role(t.Wallet), t.Side.ToString().ToLowerInvariant(), t.Tokens, t.SolValue, t.NetSol, t.Quote, t.Leg.Slot,
                        t.Leg.Slot - l.Slot, (t.Time - l.Time).TotalSeconds, t.Leg.Signature == l.Signature, string.Join(" ", t.Leg.Payments.Select(p => $"{p.To}:{p.Sol:0.#####}")), t.Leg.Signature);
        }

        using (var c = new Csv(Path.Combine(dir, "token_moves.csv"), "time_utc", "mint", "from", "from_role", "to", "to_role", "tokens", "signature"))
            foreach (var m in inv.Analyzed.Where(l => l.Market is not null).SelectMany(l => l.Market!.Moves))
                c.Row(m.Time, m.Mint, m.From, Role(m.From), m.To, Role(m.To), m.Tokens, m.Signature);

        using (var c = new Csv(Path.Combine(dir, "wallets.csv"), "wallet", "role", "score", "hard_link", "label", "launches_bought", "share_of_launches", "buys", "sells", "buy_sol", "sell_sol",
                   "net_sol", "median_buy", "buy_cv", "buy_levels", "median_slots_after_create", "median_seconds_after_create", "median_rank", "same_slot", "in_create_tx", "co_signed",
                   "tool_fee_payments", "median_sell_lag_vs_dev_s", "token_moves_with_cluster", "first_seen", "last_seen", "funder", "funded_sol", "funded_time", "evidence"))
        {
            foreach (var w in roles.Values.Where(w => w.Buys > 0 || w.Role != Analysis.Role.Buyer).OrderBy(w => w.Role).ThenByDescending(w => w.Score).ThenByDescending(w => w.TokensBought.Count))
                c.Row(w.Address, w.Role, w.Score, w.HardLink, inv.Labels.GetValueOrDefault(w.Address), w.TokensBought.Count, w.ShareOfLaunches, w.Buys, w.Sells, w.BuySol, w.SellSol,
                    w.NetSol, w.MedianBuy, w.BuyCv, string.Join(" ", Stats.Levels(w.BuySizes, 0.01, 3, 0.1).Select(l => l.Center.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))),
                    Stats.Median(w.SlotsAfterCreate), Stats.Median(w.SecondsAfterCreate), Stats.Median(w.BuyRank), w.SameSlot, w.InCreateTx, w.CoSigned, w.ToolFeePayments,
                    Stats.Median(w.SellLagVsDev), w.TokenMovesWithCluster, w.FirstSeen, w.LastSeen, w.Funding?.Funder, w.Funding?.Sol, w.Funding?.Time, string.Join("; ", w.Evidence));
        }

        using (var c = new Csv(Path.Combine(dir, "funding.csv"), "wallet", "role", "funder", "funder_label", "sol", "time_utc", "signature"))
            foreach (var (w, f) in inv.Fundings)
                c.Row(w, Role(w), f?.Funder, f?.Funder is { } fu ? inv.Labels.GetValueOrDefault(fu) : null, f?.Sol, f?.Time, f?.Signature);

        using (var c = new Csv(Path.Combine(dir, "transfers.csv"), "time_utc", "wallet", "direction", "counterparty", "counterparty_label", "counterparty_role", "amount", "asset", "kind", "signature"))
            foreach (var t in inv.DevHistory.Transfers.Concat(inv.DeepHistories.Values.SelectMany(h => h.Transfers)).OrderBy(t => t.Time))
                c.Row(t.Time, t.Wallet, t.Incoming ? "in" : "out", t.Counterparty, inv.Labels.GetValueOrDefault(t.Counterparty), Role(t.Counterparty), t.Amount, t.Asset, t.Kind, t.Signature);

        if (inv.Tool is { } tool)
            using (var c = new Csv(Path.Combine(dir, "launcher_users.csv"), "wallet", "role", "launches", "payments", "fees_sol", "first_utc", "last_utc"))
                foreach (var p in tool.Payers)
                    c.Row(p.Wallet, Role(p.Wallet), p.Launches, p.Payments, p.Sol, p.First, p.Last);
    }
}
