namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Outcomes()
    {
        md.H2("5. What happens to the tokens");
        if (_launches.Count == 0) { md.P("_No token data._"); return; }
        int complete = _launches.Count(l => l.Market!.WindowComplete);
        md.P($"Each token's first {inv.Options.TokenTx} transactions were downloaded; for {complete:N0}/{_launches.Count:N0} tokens that is their whole life. " +
             "Peak market cap uses trades of at least 0.05 SOL with a 5-trade median filter, so a single mispriced trade cannot set it.");

        md.Table(new[] { "Metric", " Median", " 25%", " 75%", " 90%", " Max" }, new List<string[]>
        {
            Row("Peak market cap (SOL)", _launches.Select(l => l.Market!.PeakMcapSol)),
            Row("Unique buyers", _launches.Select(l => (double)l.Market!.Buys.Select(t => t.Wallet).Distinct().Count())),
            Row("Outside buy volume (SOL)", _launches.Select(ExternalBuy)),
            Row("Time from launch to peak", _launches.Where(l => l.Market!.PeakTime is not null).Select(l => (l.Market!.PeakTime!.Value - l.Time).TotalSeconds), Fmt.Dur),
            Row("Lifetime, complete windows", _launches.Where(l => l.Market!.WindowComplete && l.Market.LastTrade is not null).Select(l => (l.Market!.LastTrade!.Value - l.Time).TotalSeconds), Fmt.Dur),
            Row("Dev result per token (SOL)", _launches.Select(l => l.DevPnlSol)),
        });
        int migrated = _launches.Count(l => l.Market!.Migrated);
        md.Bullet($"Migrated to an AMM: {migrated:N0} ({Share(migrated, _launches.Count)}).");
        md.Bullet($"Tokens where the dev ended in profit: {Share(_launches.Count(l => l.DevPnlSol > 0), _launches.Count)}.");
        int unpriced = _launches.Sum(l => l.Market!.Unpriced);
        if (unpriced > 0) md.Bullet($"{unpriced:N0} trades could not be valued (quote token without a price); they are excluded.");
        int unbacked = _launches.Count(l => l.Market!.UnbackedSellSol.Count > 0);
        if (unbacked > 0)
            md.Bullet($"{unbacked:N0} tokens have sells of tokens the seller never visibly bought or received ({Fmt.Sol(_launches.Sum(l => l.Market!.UnbackedSellSol.Values.Sum()))} in total): " +
                      "creator allocations on some launchpads, or tokens received through a program. These proceeds are shown separately in section 9.");

        md.H3("Best tokens by peak market cap");
        md.Table(new[] { "Token", "Launched", " Peak mcap", " Buyers", " Dev PnL", "Migrated" },
            _launches.OrderByDescending(l => l.Market!.PeakMcapSol).Take(10).Select(l => new[]
            {
                $"[{Fmt.Cell(l.Name)} ({Fmt.Cell(l.Symbol)})](https://solscan.io/token/{l.Mint})", Fmt.Time(l.Time), Fmt.Sol(l.Market!.PeakMcapSol) + Usd(l.Market.PeakMcapSol),
                $"{l.Market.Buys.Select(t => t.Wallet).Distinct().Count()}", Fmt.SSol(l.DevPnlSol), l.Market.Migrated ? "yes" : "",
            }));
    }

    static string[] Row(string name, IEnumerable<double> values, Func<double, string>? fmt = null)
    {
        var d = Stats.Of(values);
        fmt ??= v => Fmt.Num(v, "#,0.##");
        return new[] { name, fmt(d.P50), fmt(d.P25), fmt(d.P75), fmt(d.P90), fmt(d.Max) };
    }
}
