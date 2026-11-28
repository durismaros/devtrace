using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Summary()
    {
        md.H2("1. Summary");
        var all = inv.AllLaunches;
        var e = inv.Economics;
        if (all.Count == 0)
        {
            md.P("This wallet has not created any tokens. Sections below show its activity and links only.");
            return;
        }

        double days = Math.Max(1, (all[^1].Time - all[0].Time).TotalDays);
        string span = Fmt.Date(all[0].Time) == Fmt.Date(all[^1].Time) ? $"on {Fmt.Date(all[0].Time)}" : $"between {Fmt.Date(all[0].Time)} and {Fmt.Date(all[^1].Time)}";
        md.Bullet($"**{all.Count:N0} token{(all.Count == 1 ? "" : "s")} created** {span}, about **{all.Count / days:0.#} per day**. " +
                  (_launches.Count < all.Count ? $"The {_launches.Count:N0} most recent were analysed in depth." : "All were analysed in depth."));
        var pad = Stats.Top(all.Select(l => Known.ProgramName(l.Launchpad) + (l.CreateInstruction.Length > 0 ? $" `{l.CreateInstruction}`" : "")), 2);
        md.Bullet($"Launchpad: {string.Join(", ", pad.Select(p => $"{p.Key} ({Fmt.Pct(p.Share)})"))}.");

        md.Bullet($"Dev wallet result over its whole history: **{Fmt.SSol(e.Total)}**{Usd(e.Total)} = trading {Fmt.SSol(e.TradingResult)} on its launches" +
                  (e.OtherTokensResult != 0 ? $", {Fmt.SSol(e.OtherTokensResult)} on other tokens" : "") +
                  $", {Fmt.Sol(e.CreatorFees)} creator fees" + (e.Rewards > 0 ? $", {Fmt.Sol(e.Rewards)} platform rewards" : "") + "." +
                  (e.RoutedOutsideTrades > 0 ? $" Includes {Fmt.Sol(e.RoutedOutsideTrades)} of dev buys paid through a routing wallet." : ""));
        if (e.ReconciliationGap is { } gap && e.HistoryComplete)
            md.Bullet($"Balance check: the current balance implies a trading result of {Fmt.SSol(e.ImpliedTradingResult!.Value)} (gap {Fmt.SSol(gap)}; see section 9).");

        int Count(Role r) => _cluster.Count(w => w.Role == r);
        md.Bullet($"Cluster: the dev + **{Count(Role.Bundler)} bundlers**, **{Count(Role.Support)} support wallets** and {Count(Role.Operator)} other operators, all with an on-chain link; " +
                  $"{Count(Role.LikelyOperator)} more match by behaviour only. {inv.Wallets.Values.Count(w => w.Role == Role.RecurringBot)} outside wallets buy its launches repeatedly (sniper/copy bots).");
        if (inv.CoSigns.Pairs.Any(p => _confirmed.Contains(p.A) && _confirmed.Contains(p.B)))
        {
            int pairs = inv.CoSigns.Pairs.Count(p => _confirmed.Contains(p.A) && _confirmed.Contains(p.B));
            md.Bullet($"Common control is proven by co-signatures: {pairs} pair{(pairs == 1 ? "" : "s")} of cluster wallets signed the same transactions.");
        }

        var outside = e.CompleteWindows.FirstOrDefault(g => g.Group == Analysis.Economics.Outside);
        if (outside is not null)
            md.Bullet($"Outside wallets on the {e.CompleteTokens:N0} tokens whose whole life was downloaded: bought {Fmt.Sol(outside.Bought)}, sold {Fmt.Sol(outside.Sold)}, **net {Fmt.SSol(outside.BackedNet)}**: what the cluster extracted from them there.");

        int migrated = _launches.Count(l => l.Market!.Migrated);
        var peak = Stats.Of(_launches.Select(l => l.Market!.PeakMcapSol).Where(v => v > 0));
        md.Bullet($"{migrated} of {_launches.Count:N0} analysed tokens ({Share(migrated, _launches.Count)}) migrated. Median peak market cap {Fmt.Sol(peak.P50)}{Usd(peak.P50)}.");

        foreach (var r in inv.PaymentRecipients.Where(r => r.Kind == PaymentKind.BuyRouting))
            md.Bullet($"Dev buys are partly paid through {Name(r.Address)} ({r.InCreateTx + r.NearLaunch:N0} payments at launch time, median {r.MedianSol:0.###} SOL). These costs are included in the dev's result.");
        if (inv.ToolFeeRecipients.Count > 0)
        {
            var fee = Stats.Median(all.SelectMany(l => l.Payments.Where(p => inv.ToolFeeRecipients.Contains(p.To)).Select(p => p.Sol)));
            md.Bullet($"Launches pay **{fee:0.####} SOL** to the launcher's fee wallet ({inv.ToolFeeRecipients.Count} address{(inv.ToolFeeRecipients.Count > 1 ? "es" : "")})." + (inv.Tool is { } t ? " " + ToolVerdict(t) : ""));
        }
        var withX = _launches.Count(l => l.Meta?.X is not null);
        if (withX > 0) md.Bullet($"{Share(withX, _launches.Count)} of tokens link an X/Twitter account or post. {TweetLagSentence()}");
        if (inv.Funding.Of(inv.Dev) is { Funder: { } funder } f)
        {
            var src = inv.Sources.GetValueOrDefault(inv.Dev);
            md.Bullet($"The dev wallet was first funded by {Name(funder)} with {f.Sol:0.###} SOL on {Fmt.Time(f.Time)}" +
                      (src is { ViaRelay: true, Source: { } s } ? $", a relay; the money came from {Name(s)}." : "."));
        }
        md.Line();
    }
}
