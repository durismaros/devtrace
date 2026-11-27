using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void LaunchMachine()
    {
        md.H2("3. The launch machine");
        var all = inv.AllLaunches;
        if (all.Count < 2) { md.P("_Not enough launches._"); return; }

        var gaps = Stats.Of(all.Zip(all.Skip(1), (a, b) => (b.Time - a.Time).TotalSeconds));
        int activeDays = all.Select(l => l.Time.UtcDateTime.Date).Distinct().Count();
        md.Bullet($"Cadence: median {Fmt.Dur(gaps.P50)} between launches (10% of gaps under {Fmt.Dur(gaps.P10)}, 90% under {Fmt.Dur(gaps.P90)}); longest pause {Fmt.Dur(gaps.Max)}. " +
                  $"{all.Count / (double)activeDays:0.#} launches per active day over {activeDays} days.");
        var byHour = new int[24];
        foreach (var l in all) byHour[l.Time.UtcDateTime.Hour]++;
        int activeHours = byHour.Count(c => c > 0);
        md.Bullet($"Hours: launches in {activeHours}/24 UTC hours{(activeHours >= 22 ? ", around the clock: automated" : "")}. Busiest: {string.Join(", ", byHour.Select((c, h) => (c, h)).OrderByDescending(x => x.c).Take(3).Select(x => $"{x.h:00}:00 ({x.c})"))}.");
        md.Line().Line("```").Line("UTC hour  " + string.Join(" ", Enumerable.Range(0, 24).Select(h => $"{h:00}")))
            .Line("launches  " + string.Join(" ", byHour.Select(c => Bar(c, byHour.Max())))).Line("```").Line();

        md.H3("Dev buy size");
        var buys = Stats.Of(all.Select(l => l.DevBuySol));
        md.P($"Median {Fmt.Sol(buys.P50)} (10–90%: {Fmt.Sol(buys.P10)} – {Fmt.Sol(buys.P90)})." +
             (all.Any(l => l.RoutedBuySol > 0) ? $" {Share(all.Count(l => l.RoutedBuySol > 0), all.Count)} of launches pay (part of) the dev buy through a routing wallet; it is included." : ""));
        md.Table(new[] { "Dev buy level", " Launches", " Share" }, Stats.Levels(all.Select(l => l.DevBuySol), 0.05).Select(lv => new[] { Fmt.Sol(lv.Center), $"{lv.Count:N0}", Fmt.Pct(lv.Share) }));

        md.H3("Transaction fingerprint");
        md.Table(new[] { "Launchpad / instruction", " Launches" }, Stats.Top(all.Select(l => $"{Known.ProgramName(l.Launchpad)} {l.CreateInstruction}".Trim()), 5).Select(x => new[] { x.Key, $"{x.Count:N0} ({Fmt.Pct(x.Share)})" }));
        md.Table(new[] { "Programs called by the creation tx", " Launches" }, Stats.Top(all.Select(l => string.Join(" → ", l.Programs.Select(Known.ProgramName))), 5).Select(x => new[] { Fmt.Cell(x.Key), $"{x.Count:N0} ({Fmt.Pct(x.Share)})" }));
        md.Bullet($"Quote token of the bonding curve: {string.Join(", ", Stats.Top(_launches.Select(l => l.Quote), 4).Select(x => $"{x.Key} ({Fmt.Pct(x.Share)})"))}.");
        md.Bullet($"Network fee median {Stats.Median(all.Select(l => l.NetworkFeeSol)):0.######} SOL; compute-unit price set in {Share(all.Count(l => l.ComputeUnitPrice is > 0), all.Count)} of launches; Jito tip in {Share(all.Count(l => l.JitoTipSol > 0), all.Count)}.");

        if (inv.PaymentRecipients.Count > 0)
        {
            md.H3("Recurring payments around launches");
            md.P("Wallets the dev pays in its creation transactions or within seconds of them. Small recurring payments inside the creation transaction are launcher fees " +
                 "(vanity fee addresses rotate); large payments lined up with launches pay for the dev buy through another wallet.");
            md.Table(new[] { "Recipient", "Kind", " In creation tx", " Separate, at launch", " All payments", " Median SOL", " Total SOL" },
                inv.PaymentRecipients.Take(12).Select(r => new[]
                {
                    Name(r.Address), r.KindName, $"{r.InCreateTx:N0}", $"{r.NearLaunch:N0}", $"{r.Total:N0}", $"{r.MedianSol:0.####}", $"{r.Sol:#,0.###}",
                }));
        }

        int cosigned = all.Count(l => l.CoSigners.Count > 0), bundled = all.Count(l => l.BundledInCreateTx.Count > 0);
        md.Bullet($"Creation transactions co-signed by another wallet: {cosigned:N0}; with other wallets buying inside the same transaction: {bundled:N0}." +
                  (cosigned + bundled == 0 ? " Bundle buys therefore come in separate transactions right after the launch (see section 6)." : ""));
        var suffix = Stats.Top(all.Select(l => l.Mint[^4..]), 3);
        md.Bullet($"Mint address endings: {string.Join(", ", suffix.Select(s => $"`…{s.Key}` {Fmt.Pct(s.Share)}"))}{(suffix.Count > 0 && suffix[0].Share > 0.9 ? " (vanity mint addresses)" : "")}.");
    }

    static string Bar(int v, int max) => max == 0 || v == 0 ? " ." : (v * 8 / max) switch { 0 => " ▁", 1 => " ▂", 2 => " ▃", 3 => " ▄", 4 => " ▅", 5 => " ▆", 6 => " ▇", _ => " █" };
}
