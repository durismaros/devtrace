using System.Globalization;
using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Report;

/// <summary>Raw tables for spreadsheets and further analysis.</summary>
static class CsvExport
{
    public static void WriteAll(Investigation inv, string dir)
    {
        Directory.CreateDirectory(dir);
        string Role(string w) => RoleNames.Of(inv.Wallet(w)?.Role ?? Model.Role.Buyer);
        string? Label(string? a) => inv.Labels.Get(a);

        using (var c = new Csv(Path.Combine(dir, "launches.csv"), "time_utc", "mint", "name", "symbol", "launchpad", "instruction", "quote", "dev_buy_sol", "routed_buy_sol",
                   "dev_spent_sol", "dev_received_sol", "dev_routed_outside_sol", "dev_pnl_sol", "dev_sells", "network_fee", "jito_tip", "payments", "co_signers", "x_kind", "x_handle",
                   "tweet_time_utc", "telegram", "website", "created_on", "description", "image", "uri", "window_tx", "window_complete", "trades", "unique_buyers", "outside_buy_sol",
                   "peak_mcap_sol", "unbacked_sell_sol", "migrated", "signature"))
        {
            foreach (var l in inv.AllLaunches)
            {
                var m = l.Market;
                c.Row(l.Time, l.Mint, l.Name, l.Symbol, Known.ProgramName(l.Launchpad), l.CreateInstruction, l.Quote, l.DevBuySol, l.RoutedBuySol,
                    l.DevSpentSol, l.DevReceivedSol, l.DevRoutedOutsideTradesSol, l.DevPnlSol, l.DevSells, l.NetworkFeeSol, l.JitoTipSol,
                    string.Join(" ", l.Payments.Select(p => $"{p.To}:{p.Sol:0.#####}")), string.Join(" ", l.CoSigners), l.Meta?.X?.Kind, l.Meta?.X?.Handle, l.Meta?.X?.TweetTime,
                    l.Meta?.Telegram, l.Meta?.Website, l.Meta?.CreatedOn, l.Meta?.Description, l.Meta?.Image, l.Uri, m?.TxCount, m?.WindowComplete, m?.Trades.Count,
                    m?.Buys.Select(t => t.Wallet).Distinct().Count(), m?.Buys.Where(t => inv.Wallet(t.Wallet) is not { IsCluster: true }).Sum(t => t.SolValue), m?.PeakMcapSol,
                    m?.UnbackedSellSol.Values.Sum(), m?.Migrated, l.Signature);
            }
        }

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
                   "net_sol", "unbacked_sell_sol", "median_buy", "buy_cv", "buy_levels", "median_slots_after_create", "median_seconds_after_create", "median_rank", "same_slot",
                   "in_create_tx", "co_signed_launches", "buys_after_dev_sell", "share_after_dev_sell", "tool_fee_payments", "median_sell_lag_vs_dev_s", "token_moves_with_cluster",
                   "first_seen", "last_seen", "funder", "funded_sol", "funded_time", "source", "relays", "evidence"))
        {
            foreach (var w in inv.Wallets.Values.Where(w => w.Buys > 0 || w.Role != Model.Role.Buyer)
                         .OrderBy(w => w.Role).ThenByDescending(w => w.Score).ThenByDescending(w => w.TokensBought.Count))
                c.Row(w.Address, RoleNames.Of(w.Role), w.Score, w.HardLink, Label(w.Address), w.TokensBought.Count, w.ShareOfLaunches, w.Buys, w.Sells, w.BuySol, w.SellSol,
                    w.NetSol, w.UnbackedSellSol, w.MedianBuy, w.BuyCv,
                    string.Join(" ", Stats.Levels(w.BuySizes, 0.01, 3, 0.1).Select(l => l.Center.ToString("0.##", CultureInfo.InvariantCulture))),
                    Stats.Median(w.SlotsAfterCreate), Stats.Median(w.SecondsAfterCreate), Stats.Median(w.BuyRank), w.SameSlot, w.InCreateTx, w.CoSignedLaunches,
                    w.BuysAfterDevSell, w.ShareAfterDevSell, w.ToolFeePayments, Stats.Median(w.SellLagVsDev), w.TokenMovesWithCluster, w.FirstSeen, w.LastSeen,
                    w.Funding?.Funder, w.Funding?.Sol, w.Funding?.Time, w.Source?.Source, string.Join(" ", w.Source?.Relays ?? Array.Empty<string>()), string.Join("; ", w.Evidence));
        }

        using (var c = new Csv(Path.Combine(dir, "funding.csv"), "wallet", "role", "funder", "funder_label", "sol", "time_utc", "source", "source_label", "relays", "signature"))
            foreach (var (w, f) in inv.Funding.Fundings)
            {
                var s = inv.Sources.GetValueOrDefault(w);
                c.Row(w, Role(w), f?.Funder, Label(f?.Funder), f?.Sol, f?.Time, s?.Source, Label(s?.Source), string.Join(" ", s?.Relays ?? Array.Empty<string>()), f?.Signature);
            }

        using (var c = new Csv(Path.Combine(dir, "common_control.csv"), "wallet_a", "role_a", "wallet_b", "role_b", "transactions", "first_utc", "example_signature"))
            foreach (var p in inv.CoSigns.Pairs)
                c.Row(p.A, Role(p.A), p.B, Role(p.B), p.Count, p.First, p.Signature);

        using (var c = new Csv(Path.Combine(dir, "transfers.csv"), "time_utc", "wallet", "direction", "counterparty", "counterparty_label", "counterparty_role", "amount", "asset", "kind", "signature"))
            foreach (var t in inv.Histories.SelectMany(h => h.Transfers).OrderBy(t => t.Time))
                c.Row(t.Time, t.Wallet, t.Incoming ? "in" : "out", t.Counterparty, Label(t.Counterparty), Role(t.Counterparty), t.Amount, t.Asset, t.Kind, t.Signature);

        using (var c = new Csv(Path.Combine(dir, "payment_recipients.csv"), "address", "label", "kind", "in_create_tx", "near_launch", "total_payments", "sol", "median_sol"))
            foreach (var r in inv.PaymentRecipients)
                c.Row(r.Address, Label(r.Address), r.KindName, r.InCreateTx, r.NearLaunch, r.Total, r.Sol, r.MedianSol);

        if (inv.Tool is { } tool)
            using (var c = new Csv(Path.Combine(dir, "launcher_users.csv"), "wallet", "role", "launches", "payments", "fees_sol", "dust", "first_utc", "last_utc"))
                foreach (var p in tool.Payers)
                    c.Row(p.Wallet, Role(p.Wallet), p.Launches, p.Payments, p.Sol, p.IsDust, p.First, p.Last);
    }
}
