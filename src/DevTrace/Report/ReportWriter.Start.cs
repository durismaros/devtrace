namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void HowItStarted()
    {
        md.H2("2. How it started");
        var h = inv.DevHistory;
        md.P($"History: {h.TxCount:N0} transactions from {Fmt.Time(h.First)} to {Fmt.Time(h.Last)}" +
             (h.Complete ? " (complete)." : h.Capped ? " (capped by --max-tx; the start is missing)." : " (partial)."));

        var chain = inv.Funding.Chain(inv.Dev);
        if (chain.Count > 0)
        {
            md.H3("Funding chain");
            md.Table(new[] { "Wallet", "First funded by", " SOL", "When", "Note" }, chain.Select(f => new[]
            {
                Name(f.Wallet), f.Funder is null ? "unknown" : Name(f.Funder), $"{f.Sol:0.###}", Fmt.Time(f.Time),
                inv.Sources.GetValueOrDefault(f.Wallet) is { ViaRelay: true } s && s.Relays.Contains(f.Funder ?? "") ? "funder is a one-time relay" : "",
            }));
        }

        md.H3("First transactions");
        md.Table(new[] { "Time", "What", "Tx" }, h.Earliest.Take(15).Select(s => new[] { Fmt.Time(s.Time), Fmt.Cell(Shorten(s.What)), Fmt.Tx(s.Signature) }));

        if (inv.AllLaunches.Count > 0)
        {
            var first = inv.AllLaunches[0];
            string sinceFunding = inv.Funding.Of(inv.Dev)?.Time is { } ft ? $", {Fmt.Dur((first.Time - ft).TotalSeconds)} after it was funded" : "";
            md.P($"First launch: **{Fmt.Cell(first.Name)} ({Fmt.Cell(first.Symbol)})** on {Fmt.Time(first.Time)}{sinceFunding}, dev buy {Fmt.Sol(first.DevBuySol)}.");
        }
        if (inv.DevOtherTrades.Count > 0)
            md.P($"Besides its own launches the dev traded {inv.DevOtherTrades.Select(t => t.Mint).Distinct().Count():N0} other tokens ({inv.DevOtherTrades.Count:N0} trades, net {Fmt.SSol(inv.DevOtherTrades.Sum(t => t.NetSol))}).");

        md.H3("Ramp-up by week");
        md.Table(new[] { "Week of", " Launches", " Per day", " Median dev buy", " Dev PnL", " Cumulative" }, WeeklyRows());
    }

    IEnumerable<string[]> WeeklyRows()
    {
        double cum = 0;
        foreach (var g in inv.AllLaunches.GroupBy(l => WeekStart(l.Time)).OrderBy(g => g.Key))
        {
            double pnl = g.Sum(l => l.DevPnlSol);
            cum += pnl;
            int activeDays = g.Select(l => l.Time.UtcDateTime.Date).Distinct().Count();
            yield return new[]
            {
                g.Key.ToString("yyyy-MM-dd"), $"{g.Count():N0}", $"{g.Count() / (double)Math.Max(1, activeDays):0.#}",
                Fmt.Sol(Stats.Median(g.Select(l => l.DevBuySol))), Fmt.SSol(pnl), Fmt.SSol(cum),
            };
        }
    }

    static DateTime WeekStart(DateTimeOffset t) => t.UtcDateTime.Date.AddDays(-(((int)t.UtcDateTime.DayOfWeek + 6) % 7));
}
