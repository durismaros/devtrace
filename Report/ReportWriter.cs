using System.Globalization;
using System.Text.RegularExpressions;
using DevTrace.Analysis;
using DevTrace.Solana;
using DevTrace.Util;

namespace DevTrace.Report;

/// <summary>Builds report.md: what the dev does, how it started, how tokens are chosen, who buys, how wallets link and what it earns.</summary>
sealed partial class ReportWriter(Investigation inv)
{
    readonly Md md = new();
    List<Launch> _launches = new();
    List<WalletProfile> _cluster = new();
    double _usdNow = double.NaN;

    public string Build()
    {
        _launches = inv.Analyzed.Where(l => l.Market is not null).ToList();
        _cluster = inv.Wallets.Values.Where(w => w.Role is Role.Operator or Role.LikelyOperator).OrderByDescending(w => w.Score).ThenByDescending(w => w.BuySol).ToList();
        _usdNow = inv.Pricing.UsdPerSol(DateTimeOffset.UtcNow);

        md.H1($"Dev investigation: {inv.Dev}");
        md.P($"{Fmt.Acct(inv.Dev, inv.Dev)} · generated {Fmt.Time(DateTimeOffset.UtcNow)} · all times UTC" +
             (double.IsNaN(_usdNow) ? "" : $" · USD at {Fmt.Usd(_usdNow)}/SOL"));

        Summary();
        HowItStarted();
        LaunchMachine();
        TokenSelection();
        Outcomes();
        Cluster();
        Links();
        Tool();
        Economics();
        Coverage();
        return md.ToString();
    }

    string Usd(double sol) => double.IsNaN(_usdNow) ? "" : $" ({Fmt.Usd(sol * _usdNow)})";
    string Name(string a) => a == inv.Dev ? "**DEV**" : Fmt.Acct(a, inv.Labels.TryGetValue(a, out var l) ? $"{l}" : null);
    string RoleName(Role? r) => r switch
    {
        null => "",
        Role.Dev => "dev", Role.Operator => "operator", Role.LikelyOperator => "likely operator", Role.RecurringBot => "recurring bot", _ => "buyer",
    };
    WalletProfile? W(string a) => inv.Wallets.GetValueOrDefault(a);

    // ------------------------------------------------------------------ 1. summary

    void Summary()
    {
        md.H2("1. Summary");
        var all = inv.AllLaunches;
        if (all.Count == 0)
        {
            md.P("This wallet has not created any tokens. Sections below show its activity and links only.");
            return;
        }
        double days = Math.Max(1, (all[^1].Time - all[0].Time).TotalDays);
        md.Bullet($"**{all.Count:N0} tokens created** between {Fmt.Date(all[0].Time)} and {Fmt.Date(all[^1].Time)}, about **{all.Count / days:0.#} per day**. {(_launches.Count < all.Count ? $"The {_launches.Count:N0} most recent were analysed in depth." : "All were analysed in depth.")}");

        var pad = Stats.Top(all.Select(l => Known.ProgramName(l.Launchpad) + (l.CreateInstruction.Length > 0 ? $" `{l.CreateInstruction}`" : "")), 2);
        md.Bullet($"Launchpad: {string.Join(", ", pad.Select(p => $"{p.Key} ({Fmt.Pct(p.Share)})"))}.");

        double devPnl = _launches.Sum(l => l.DevPnlSol);
        double fees = CreatorFees();
        md.Bullet($"Dev's realized result on the analysed tokens: **{Fmt.SSol(devPnl)}**{Usd(devPnl)} from trading, plus {Fmt.Sol(fees)} creator fees.");

        var ops = _cluster.Count(w => w.Role == Role.Operator);
        var likely = _cluster.Count(w => w.Role == Role.LikelyOperator);
        var bots = inv.Wallets.Values.Count(w => w.Role == Role.RecurringBot);
        md.Bullet($"Operator cluster: the dev + **{ops} confirmed** (on-chain link) and {likely} likely (behaviour only) wallets. {bots} outside wallets buy its launches repeatedly (sniper/copy bots).");

        var ext = ExternalFlows();
        md.Bullet($"In the downloaded trading windows, outside wallets put in {Fmt.Sol(ext.Bought)} and took out {Fmt.Sol(ext.Sold)}: **net {Fmt.SSol(ext.Sold - ext.Bought)}** for outsiders, i.e. what the cluster extracted from them.");

        int migrated = _launches.Count(l => l.Market!.Migrated);
        var peak = Stats.Of(_launches.Select(l => l.Market!.PeakMcapSol).Where(v => v > 0));
        md.Bullet($"{migrated} of {_launches.Count:N0} analysed tokens ({Fmt.Pct(migrated / (double)Math.Max(1, _launches.Count))}) migrated. Median peak market cap {Fmt.Sol(peak.P50)}{Usd(peak.P50)}.");

        if (inv.ToolFeeRecipients.Count > 0)
        {
            var fee = Stats.Median(_launches.SelectMany(l => l.Payments.Where(p => inv.ToolFeeRecipients.Contains(p.To)).Select(p => p.Sol)));
            md.Bullet($"Every launch pays **{fee:0.####} SOL** to {string.Join(", ", inv.ToolFeeRecipients.Select(r => Name(r)))}: the launcher tool's fee wallet." +
                (inv.Tool is { } t ? $" {t.Payers.Count(p => p.Launches > 0)} wallet(s) have launched tokens through it." : ""));
        }
        var withX = _launches.Count(l => l.Meta?.X is not null);
        if (withX > 0) md.Bullet($"{Fmt.Pct(withX / (double)_launches.Count)} of tokens link an X/Twitter account or post. {TweetLagSentence()}");
        if (inv.Fundings.GetValueOrDefault(inv.Dev) is { } f)
            md.Bullet($"The dev wallet was first funded by {Name(f.Funder!)} with {f.Sol:0.###} SOL on {Fmt.Time(f.Time ?? default)}.");
        md.Line();
    }

    // ------------------------------------------------------------------ 2. how it started

    void HowItStarted()
    {
        md.H2("2. How it started");
        var h = inv.DevHistory;
        md.P($"History: {h.TxCount:N0} transactions from {(h.First is { } a ? Fmt.Time(a) : "?")} to {(h.Last is { } b ? Fmt.Time(b) : "?")}" +
             (h.Complete ? " (complete)." : h.Capped ? " (capped by --max-tx; the start is missing)." : " (partial)."));

        var chain = FundingChain(inv.Dev);
        if (chain.Count > 0)
        {
            md.H3("Funding chain");
            md.Table(new[] { "Wallet", "First funded by", " SOL", "When" },
                chain.Select(f => new[] { Name(f.Wallet), f.Funder is null ? "unknown" : Name(f.Funder), $"{f.Sol:0.###}", f.Time is { } t ? Fmt.Time(t) : "" }));
        }

        md.H3("First transactions");
        md.Table(new[] { "Time", "What", "Tx" }, h.Earliest.Take(15).Select(s => new[] { Fmt.Time(s.Time), Fmt.Cell(Shorten(s.What)), Fmt.Tx(s.Signature) }));

        if (inv.AllLaunches.Count > 0)
        {
            var first = inv.AllLaunches[0];
            string sinceFunding = inv.Fundings.GetValueOrDefault(inv.Dev)?.Time is { } ft ? $", {Fmt.Dur((first.Time - ft).TotalSeconds)} after it was funded" : "";
            md.P($"First launch: **{Fmt.Cell(first.Name)} ({Fmt.Cell(first.Symbol)})** on {Fmt.Time(first.Time)}{sinceFunding}, dev buy {Fmt.Sol(first.DevBuySol)}.");
        }
        if (inv.DevOtherTrades.Count > 0)
        {
            double pnl = inv.DevOtherTrades.Sum(t => t.NetSol);
            md.P($"Besides its own launches the dev traded {inv.DevOtherTrades.Select(t => t.Mint).Distinct().Count():N0} other tokens ({inv.DevOtherTrades.Count:N0} trades, net {Fmt.SSol(pnl)}).");
        }

        md.H3("Ramp-up by week");
        md.Table(new[] { "Week of", " Launches", " Per day", " Median dev buy", " Dev PnL", " Cumulative" },
            WeeklyRows());
    }

    IEnumerable<string[]> WeeklyRows()
    {
        double cum = 0;
        foreach (var g in inv.AllLaunches.GroupBy(l => WeekStart(l.Time)).OrderBy(g => g.Key))
        {
            var analysed = g.Where(l => l.Market is not null).ToList();
            double pnl = analysed.Sum(l => l.DevPnlSol);
            cum += pnl;
            int activeDays = g.Select(l => l.Time.UtcDateTime.Date).Distinct().Count();
            yield return new[] { g.Key.ToString("yyyy-MM-dd"), $"{g.Count():N0}", $"{g.Count() / (double)Math.Max(1, activeDays):0.#}",
                Fmt.Sol(Stats.Median(g.Select(l => l.DevBuySol))), analysed.Count > 0 ? Fmt.SSol(pnl) : "n/a", analysed.Count > 0 ? Fmt.SSol(cum) : "n/a" };
        }
    }

    static DateTime WeekStart(DateTimeOffset t) => t.UtcDateTime.Date.AddDays(-(((int)t.UtcDateTime.DayOfWeek + 6) % 7));

    List<Funding> FundingChain(string start)
    {
        var chain = new List<Funding>();
        var seen = new HashSet<string>();
        string? cur = start;
        while (cur is not null && seen.Add(cur) && inv.Fundings.GetValueOrDefault(cur) is { } f)
        {
            chain.Add(f);
            cur = f.Funder;
        }
        return chain;
    }

    // ------------------------------------------------------------------ 3. launch machine

    void LaunchMachine()
    {
        md.H2("3. The launch machine");
        var all = inv.AllLaunches;
        if (all.Count < 2) { md.P("_Not enough launches._"); return; }

        var gaps = all.Zip(all.Skip(1), (a, b) => (b.Time - a.Time).TotalSeconds).ToList();
        var g = Stats.Of(gaps);
        var activeDays = all.Select(l => l.Time.UtcDateTime.Date).Distinct().Count();
        md.Bullet($"Cadence: median {Fmt.Dur(g.P50)} between launches (10% of gaps under {Fmt.Dur(g.P10)}, 90% under {Fmt.Dur(g.P90)}); longest pause {Fmt.Dur(g.Max)}. {all.Count / (double)activeDays:0.#} launches per active day over {activeDays} days.");
        var byHour = new int[24];
        foreach (var l in all) byHour[l.Time.UtcDateTime.Hour]++;
        int activeHours = byHour.Count(c => c > 0);
        md.Bullet($"Hours: launches in {activeHours}/24 UTC hours{(activeHours >= 22 ? " — runs around the clock, i.e. automated" : "")}. Busiest: {string.Join(", ", byHour.Select((c, h) => (c, h)).OrderByDescending(x => x.c).Take(3).Select(x => $"{x.h:00}:00 ({x.c})"))}.");
        md.Line().Line("```").Line("UTC hour  " + string.Join(" ", Enumerable.Range(0, 24).Select(h => $"{h:00}"))).Line("launches  " + string.Join(" ", byHour.Select(c => Bar(c, byHour.Max())))).Line("```").Line();

        md.H3("Dev buy size");
        var buys = Stats.Of(all.Select(l => l.DevBuySol));
        md.P($"Median {Fmt.Sol(buys.P50)} (10–90%: {Fmt.Sol(buys.P10)} – {Fmt.Sol(buys.P90)}).");
        md.Table(new[] { "Dev buy level", " Launches", " Share" }, Stats.Levels(all.Select(l => l.DevBuySol), 0.05).Select(lv => new[] { Fmt.Sol(lv.Center), $"{lv.Count:N0}", Fmt.Pct(lv.Share) }));

        md.H3("Transaction fingerprint");
        md.Table(new[] { "Launchpad / instruction", " Launches" }, Stats.Top(all.Select(l => $"{Known.ProgramName(l.Launchpad)} {l.CreateInstruction}".Trim()), 5).Select(x => new[] { x.Key, $"{x.Count:N0} ({Fmt.Pct(x.Share)})" }));
        md.Table(new[] { "Programs called by the creation tx", " Launches" }, Stats.Top(all.Select(l => string.Join(" → ", l.Programs.Select(Known.ProgramName))), 5).Select(x => new[] { Fmt.Cell(x.Key), $"{x.Count:N0} ({Fmt.Pct(x.Share)})" }));
        md.Bullet($"Quote token of the bonding curve: {string.Join(", ", Stats.Top(_launches.Select(l => l.Quote ?? "SOL"), 4).Select(x => $"{x.Key} ({Fmt.Pct(x.Share)})"))}.");
        md.Bullet($"Network fee median {Stats.Median(all.Select(l => l.NetworkFeeSol)):0.######} SOL; compute-unit price set in {Fmt.Pct(all.Count(l => l.ComputeUnitPrice is > 0) / (double)all.Count)} of launches; Jito tip in {Fmt.Pct(all.Count(l => l.JitoTipSol > 0) / (double)all.Count)}.");
        var pay = all.SelectMany(l => l.Payments).GroupBy(p => p.To).OrderByDescending(x => x.Count()).Take(5).ToList();
        if (pay.Count > 0)
            md.Table(new[] { "Paid in creation tx to", " Launches", " Typical SOL", "Meaning" },
                pay.Select(p => new[] { Name(p.Key), $"{p.Count():N0}", $"{Stats.Median(p.Select(x => x.Sol)):0.####}", inv.ToolFeeRecipients.Contains(p.Key) ? "launcher fee wallet (recurring)" : "occasional payment" }));
        int cosigned = all.Count(l => l.CoSigners.Count > 0), bundled = all.Count(l => l.BundledInCreateTx.Count > 0);
        md.Bullet($"Creation transactions co-signed by another wallet: {cosigned:N0}; with other wallets buying inside the same transaction: {bundled:N0}. {(cosigned + bundled == 0 ? "Bundle buys therefore come in separate transactions right after the launch (see section 6)." : "")}");
        var suffix = Stats.Top(all.Select(l => l.Mint[^4..]), 3);
        md.Bullet($"Mint address endings: {string.Join(", ", suffix.Select(s => $"`…{s.Key}` {Fmt.Pct(s.Share)}"))}{(suffix.Count > 0 && suffix[0].Share > 0.9 ? " (vanity mint addresses)" : "")}.");
    }

    static string Bar(int v, int max) => max == 0 || v == 0 ? " ." : (v * 8 / max) switch { 0 => " ▁", 1 => " ▂", 2 => " ▃", 3 => " ▄", 4 => " ▅", 5 => " ▆", 6 => " ▇", _ => " █" };

    // ------------------------------------------------------------------ 4. token selection

    void TokenSelection()
    {
        md.H2("4. How the tokens are chosen");
        var ls = _launches.Where(l => l.Meta is not null).ToList();
        if (ls.Count == 0) { md.P("_No metadata._"); return; }
        int n = ls.Count;

        var names = ls.Select(l => (l.Name ?? "").Trim()).ToList();
        var dupNames = names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1).OrderByDescending(x => x.Count()).Take(10).ToList();
        md.Bullet($"Names: {names.Distinct(StringComparer.OrdinalIgnoreCase).Count():N0} distinct out of {n:N0}; ticker equals the name in {Fmt.Pct(ls.Count(l => string.Equals(l.Symbol, l.Name, StringComparison.OrdinalIgnoreCase)) / (double)n)}; " +
                  $"all-caps tickers {Fmt.Pct(ls.Count(l => l.Symbol is { Length: > 0 } s && s == s.ToUpperInvariant()) / (double)n)}; non-ASCII/emoji in {Fmt.Pct(ls.Count(l => (l.Name ?? "").Any(c => c > 127)) / (double)n)}; median name length {Stats.Median(names.Select(x => (double)x.Length)):0}.");
        if (dupNames.Count > 0) md.Bullet($"Re-used names: {string.Join(", ", dupNames.Select(d => $"\"{Fmt.Cell(d.Key)}\" ×{d.Count()}"))}.");
        var words = ls.SelectMany(l => WordSplit().Split((l.Name ?? "") + " " + (l.Symbol ?? "")).Where(w => w.Length >= 3).Select(w => w.ToLowerInvariant())).Where(w => !StopWords.Contains(w));
        md.Bullet($"Most common words: {string.Join(", ", Stats.Top(words, 15).Select(x => $"{x.Key} ({x.Count})"))}.");

        md.H3("Metadata & socials");
        int loaded = ls.Count(l => l.Meta!.OffChainLoaded);
        md.Bullet($"Off-chain metadata loaded for {loaded:N0}/{n:N0} tokens.");
        md.Bullet($"Created on (metadata `createdOn`): {Join(Stats.Top(ls.Select(l => l.Meta!.CreatedOn ?? "(none)"), 4))}.");
        md.Bullet($"Metadata host: {Join(Stats.Top(ls.Select(l => Host(l.Uri)), 4))}. Image host: {Join(Stats.Top(ls.Select(l => Host(l.Meta!.Image)), 3))}.");
        md.Bullet($"X/Twitter link: {Fmt.Pct(ls.Count(l => l.Meta!.X is not null) / (double)n)} ({Join(Stats.Top(ls.Where(l => l.Meta!.X is not null).Select(l => l.Meta!.X!.Kind), 5))}). Telegram: {Fmt.Pct(ls.Count(l => l.Meta!.Telegram is not null) / (double)n)}. Website: {Fmt.Pct(ls.Count(l => l.Meta!.Website is not null) / (double)n)}.");
        var handles = Stats.Top(ls.Select(l => l.Meta!.X?.Handle).OfType<string>().Select(h => "@" + h.ToLowerInvariant()), 12);
        if (handles.Count > 0) md.Bullet($"X accounts referenced most: {string.Join(", ", handles.Select(h => $"{h.Key} ({h.Count})"))}.");
        var domains = Stats.Top(ls.Select(l => Host(l.Meta!.Website)).Where(h => h != "(none)"), 8);
        if (domains.Count > 0) md.Bullet($"Website domains: {Join(domains)}.");

        var lags = ls.Where(l => l.Meta!.X?.TweetTime is not null).Select(l => (l.Time - l.Meta!.X!.TweetTime!.Value).TotalSeconds).Where(s => s > -600).ToList();
        if (lags.Count >= 5)
        {
            var d = Stats.Of(lags);
            md.Bullet($"**Tweet → launch delay** ({lags.Count} tokens linking a specific post): median {Fmt.Dur(d.P50)}, 25% within {Fmt.Dur(d.P25)}, {Fmt.Pct(lags.Count(x => x <= 300) / (double)lags.Count)} within 5 minutes. " +
                      (d.P50 <= 900 ? "Tokens are launched on fresh posts: the tool watches X and turns new posts into tokens (narrative sniping)." : "Posts are usually not fresh, so this is not tweet-sniping."));
        }

        var images = ls.Select(l => l.Meta!.Image).OfType<string>().GroupBy(x => x).Where(x => x.Count() > 1).ToList();
        var uris = ls.Select(l => l.Uri).OfType<string>().GroupBy(x => x).Where(x => x.Count() > 1).ToList();
        var descs = ls.Select(l => l.Meta!.Description).Where(x => !string.IsNullOrWhiteSpace(x)).GroupBy(x => x!).Where(x => x.Count() > 1).OrderByDescending(x => x.Count()).ToList();
        md.Bullet($"Re-use: {images.Count} images used more than once ({images.Sum(x => x.Count())} tokens), {uris.Count} metadata URIs re-used, {descs.Count} descriptions re-used.");
        if (descs.Count > 0) md.Bullet($"Most re-used description: \"{Fmt.Cell(descs[0].Key)}\" ×{descs[0].Count()}.");
        md.Bullet($"Empty description: {Fmt.Pct(ls.Count(l => string.IsNullOrWhiteSpace(l.Meta!.Description)) / (double)n)}.");

        md.H3("What pays off for the dev");
        md.P("Median dev result and outside demand per token, by token feature. Shows what the tool optimises for.");
        var groups = new List<(string Feature, Func<Launch, string> Key)>
        {
            ("X link", l => l.Meta!.X?.Kind ?? "none"),
            ("Website", l => l.Meta!.Website is null ? "no" : "yes"),
            ("Quote", l => l.Quote ?? "SOL"),
            ("Dev buy", l => l.DevBuySol < 2 ? "< 2 SOL" : l.DevBuySol < 6 ? "2–6 SOL" : l.DevBuySol < 10 ? "6–10 SOL" : "≥ 10 SOL"),
            ("Created on", l => l.Meta!.CreatedOn ?? "(none)"),
        };
        var rows = new List<string[]>();
        foreach (var (feature, key) in groups)
            foreach (var grp in ls.GroupBy(key).Where(x => x.Count() >= 3).OrderByDescending(x => x.Count()).Take(5))
            {
                var list = grp.ToList();
                rows.Add(new[] { feature, Fmt.Cell(grp.Key), $"{list.Count:N0}", Fmt.SSol(Stats.Median(list.Select(l => l.DevPnlSol))), Fmt.Pct(list.Count(l => l.DevPnlSol > 0) / (double)list.Count),
                    Fmt.Sol(Stats.Median(list.Select(l => ExternalBuy(l)))), Fmt.Sol(Stats.Median(list.Select(l => l.Market!.PeakMcapSol))) });
            }
        md.Table(new[] { "Feature", "Value", " Tokens", " Median dev PnL", " Dev profitable", " Median outside buys", " Median peak mcap" }, rows);

        md.H3("Latest launches");
        md.Table(new[] { "Time", "Name", "Ticker", "X", " Dev buy", " Outside buys", " Peak mcap", " Dev PnL", "Mint" },
            _launches.OrderByDescending(l => l.Time).Take(25).Select(l => new[]
            {
                Fmt.Time(l.Time), Fmt.Cell(l.Name), Fmt.Cell(l.Symbol), XCell(l.Meta?.X), Fmt.Sol(l.DevBuySol), Fmt.Sol(ExternalBuy(l)),
                Fmt.Sol(l.Market!.PeakMcapSol), Fmt.SSol(l.DevPnlSol), $"[{Fmt.Short(l.Mint)}](https://solscan.io/token/{l.Mint})",
            }));
    }

    string TweetLagSentence()
    {
        var lags = _launches.Where(l => l.Meta?.X?.TweetTime is not null).Select(l => (l.Time - l.Meta!.X!.TweetTime!.Value).TotalSeconds).Where(s => s > -600).ToList();
        return lags.Count >= 5 ? $"Median delay from the linked post to the launch: **{Fmt.Dur(Stats.Median(lags))}**." : "";
    }

    static string XCell(XLink? x) => x is null ? "" : x.Kind switch
    {
        "status" => x.Handle is null ? "post" : $"post @{x.Handle}",
        "profile" => $"@{x.Handle}",
        _ => x.Kind,
    };

    static string Host(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "(none)";
        return Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant().Replace("www.", "") : "(invalid)";
    }

    static string Join(IEnumerable<(string Key, int Count, double Share)> items) => string.Join(", ", items.Select(x => $"{Fmt.Cell(x.Key)} {Fmt.Pct(x.Share)}"));

    static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase) { "the", "and", "for", "you", "coin", "token", "official", "sol", "solana", "with", "this", "that" };

    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex WordSplit();

    // ------------------------------------------------------------------ 5. outcomes

    void Outcomes()
    {
        md.H2("5. What happens to the tokens");
        if (_launches.Count == 0) { md.P("_No token data._"); return; }
        int complete = _launches.Count(l => l.Market!.WindowComplete);
        md.P($"Each token's first {inv.Options.TokenTx} transactions were downloaded; for {complete:N0}/{_launches.Count:N0} tokens that is their whole life.");

        var rows = new List<string[]>
        {
            Row("Peak market cap (SOL)", _launches.Select(l => l.Market!.PeakMcapSol)),
            Row("Unique buyers", _launches.Select(l => (double)l.Market!.Buys.Select(t => t.Wallet).Distinct().Count())),
            Row("Outside buy volume (SOL)", _launches.Select(ExternalBuy)),
            Row("Time from launch to peak (s)", _launches.Where(l => l.Market!.PeakTime is not null).Select(l => (l.Market!.PeakTime!.Value - l.Time).TotalSeconds), Fmt.Dur),
            Row("Lifetime, complete windows (s)", _launches.Where(l => l.Market!.WindowComplete && l.Market.LastTrade is not null).Select(l => (l.Market!.LastTrade!.Value - l.Time).TotalSeconds), Fmt.Dur),
            Row("Dev result per token (SOL)", _launches.Select(l => l.DevPnlSol)),
        };
        md.Table(new[] { "Metric", " Median", " 25%", " 75%", " 90%", " Max" }, rows);
        int migrated = _launches.Count(l => l.Market!.Migrated);
        md.Bullet($"Migrated to an AMM: {migrated:N0} ({Fmt.Pct(migrated / (double)_launches.Count)}).");
        md.Bullet($"Tokens where the dev ended in profit: {Fmt.Pct(_launches.Count(l => l.DevPnlSol > 0) / (double)_launches.Count)}.");
        int unpriced = _launches.Sum(l => l.Market!.Unpriced);
        if (unpriced > 0) md.Bullet($"{unpriced:N0} trades could not be valued (quote token without a price); they are excluded.");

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

    // ------------------------------------------------------------------ 6. cluster

    void Cluster()
    {
        md.H2("6. Buyers: the operator cluster vs. everyone else");
        md.P("A wallet is an **operator** when an on-chain link ties it to the dev or another operator (co-signed launch, funding, SOL transfers, token transfers, " +
             "same launcher fee wallet) and its behaviour fits. **Likely operator** = behaviour only (buys seconds after creation in many launches, fixed size, sells with the dev, profitable). " +
             "**Recurring bots** buy many launches but have no link and usually lose money: they are the outside sniper/copy-trading bots the scheme feeds on.");

        md.Table(new[] { "Wallet", "Role", " Score", " Launches", " Buys", " Median buy", " Buy levels", " Slots after create", " Net SOL", "First funder", "Evidence" },
            new[] { W(inv.Dev) }.OfType<WalletProfile>().Concat(_cluster).Take(40).Select(w => new[]
            {
                Name(w.Address), RoleName(w.Role), w.Role == Role.Dev ? "" : $"{w.Score}", $"{w.TokensBought.Count:N0} ({Fmt.Pct(w.ShareOfLaunches)})", $"{w.Buys:N0}",
                Fmt.Num(w.MedianBuy, "0.###"), string.Join(" / ", Stats.Levels(w.BuySizes, 0.01, 3, 0.1).Select(l => $"{l.Center:0.##}")),
                Fmt.Num(Stats.Median(w.SlotsAfterCreate), "0.#"), Fmt.SSol(w.NetSol), w.Funding?.Funder is { } f ? Name(f) : "",
                Fmt.Cell(string.Join("; ", w.Evidence)),
            }), "No operator wallets found besides the dev.");

        if (_launches.Count > 0)
        {
            var clusterSet = new HashSet<string>(_cluster.Select(w => w.Address)) { inv.Dev };
            var early = _launches.SelectMany(l => l.Market!.Buys.GroupBy(t => t.Wallet).Select(g => g.First()).OrderBy(t => t.Leg.Slot).ThenBy(t => t.Leg.Index).Take(5)).ToList();
            double clusterVol = _launches.Sum(l => l.Market!.Buys.Where(t => clusterSet.Contains(t.Wallet)).Sum(t => t.SolValue));
            double totalVol = _launches.Sum(l => l.Market!.Buys.Sum(t => t.SolValue));
            md.Bullet($"First 5 buyers of each token: {Fmt.Pct(early.Count(t => clusterSet.Contains(t.Wallet)) / (double)Math.Max(1, early.Count))} are the dev/cluster, {Fmt.Pct(early.Count(t => W(t.Wallet)?.Role == Role.RecurringBot) / (double)Math.Max(1, early.Count))} recurring bots.");
            md.Bullet($"Share of all buy volume in the windows: cluster {Fmt.Pct(clusterVol / Math.Max(1e-9, totalVol))}, outsiders {Fmt.Pct(1 - clusterVol / Math.Max(1e-9, totalVol))}.");

            var example = _launches.OrderByDescending(l => l.Time).FirstOrDefault(l => l.Market!.Trades.Count >= 5);
            if (example is not null)
            {
                md.H3($"Anatomy of a launch: {Fmt.Cell(example.Name)} ({Fmt.Cell(example.Symbol)}), {Fmt.Time(example.Time)}");
                md.Table(new[] { "+Time", " Slot", "Wallet", "Role", "Side", " SOL", "Tx" },
                    example.Market!.Trades.Take(25).Select(t => new[]
                    {
                        Fmt.Dur((t.Time - example.Time).TotalSeconds), $"+{t.Leg.Slot - example.Slot}", Name(t.Wallet), RoleName(W(t.Wallet)?.Role),
                        t.Side.ToString().ToLowerInvariant(), $"{t.SolValue:0.###}", Fmt.Tx(t.Leg.Signature),
                    }));
            }
        }

        var bots = inv.Wallets.Values.Where(w => w.Role == Role.RecurringBot).OrderByDescending(w => w.TokensBought.Count).Take(20).ToList();
        md.H3("Recurring outside buyers (sniper / copy bots)");
        md.Table(new[] { "Wallet", " Launches", " Median buy", " Slots after create", " Net SOL", "First funder" },
            bots.Select(w => new[]
            {
                Name(w.Address), $"{w.TokensBought.Count:N0} ({Fmt.Pct(w.ShareOfLaunches)})", Fmt.Num(w.MedianBuy, "0.###"), Fmt.Num(Stats.Median(w.SlotsAfterCreate), "0.#"),
                Fmt.SSol(w.NetSol), w.Funding?.Funder is { } f ? Name(f) : "",
            }), "None.");
    }

    // ------------------------------------------------------------------ 7. links

    void Links()
    {
        md.H2("7. How the wallets are linked");
        var clusterSet = new HashSet<string>(_cluster.Select(w => w.Address)) { inv.Dev };

        md.H3("First funders");
        var fundRows = inv.Fundings.Where(kv => kv.Value is not null && (clusterSet.Contains(kv.Key) || kv.Key == inv.Dev))
            .OrderBy(kv => kv.Value!.Time).Select(kv => new[] { Name(kv.Key), RoleName(W(kv.Key)?.Role), Name(kv.Value!.Funder!), $"{kv.Value.Sol:0.###}", kv.Value.Time is { } t ? Fmt.Time(t) : "" });
        md.Table(new[] { "Wallet", "Role", "Funded by", " SOL", "When" }, fundRows, "No funding data.");

        var shared = inv.Fundings.Where(kv => kv.Value?.Funder is not null).GroupBy(kv => kv.Value!.Funder!)
            .Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()).Take(15).ToList();
        if (shared.Count > 0)
        {
            md.H3("Shared funders");
            md.Table(new[] { "Funder", "Funded wallets", "Amounts (SOL)" }, shared.Select(g => new[]
            {
                Name(g.Key) + (inv.IsExchange(g.Key) ? " (exchange)" : ""), string.Join(", ", g.Select(kv => Name(kv.Key))), string.Join(", ", g.Select(kv => $"{kv.Value!.Sol:0.##}")),
            }));
        }

        var internalFlows = inv.Flows().Where(f => clusterSet.Contains(f.From) && clusterSet.Contains(f.To))
            .GroupBy(f => (f.From, f.To, f.Asset)).OrderByDescending(g => g.Sum(f => f.Amount)).Take(20).ToList();
        md.H3("Transfers inside the cluster");
        md.Table(new[] { "From", "To", " Count", " Total", "Asset", "First", "Last" }, internalFlows.Select(g => new[]
        {
            Name(g.Key.From), Name(g.Key.To), $"{g.Count()}", $"{g.Sum(f => f.Amount):#,0.###}", g.Key.Asset, Fmt.Date(g.Min(f => f.Time)), Fmt.Date(g.Max(f => f.Time)),
        }), "None found in the downloaded histories.");

        foreach (var h in new[] { inv.DevHistory }.Concat(inv.DeepHistories.Values))
        {
            var flows = h.Transfers.Where(t => t.IsPlainTransfer).ToList();
            if (flows.Count == 0) continue;
            md.H3($"Money flows of {(h.Address == inv.Dev ? "the dev" : Fmt.Short(h.Address))}");
            md.P($"{h.TxCount:N0} transactions, {(h.First is { } a ? Fmt.Date(a) : "?")} – {(h.Last is { } b ? Fmt.Date(b) : "?")}. In: {Fmt.Sol(flows.Where(t => t.Incoming && t.Asset == "SOL").Sum(t => t.Amount))}, out: {Fmt.Sol(flows.Where(t => !t.Incoming && t.Asset == "SOL").Sum(t => t.Amount))}." +
                 (flows.Any(t => t.Asset == "USD") ? $" Stablecoins in ${flows.Where(t => t.Incoming && t.Asset == "USD").Sum(t => t.Amount):#,0}, out ${flows.Where(t => !t.Incoming && t.Asset == "USD").Sum(t => t.Amount):#,0}." : ""));
            md.Table(new[] { "Direction", "Counterparty", "Role", " Count", " Total", "Asset", "First", "Last" },
                flows.GroupBy(t => (t.Incoming, t.Counterparty, t.Asset)).OrderByDescending(g => g.Sum(t => t.Amount)).Take(15).Select(g => new[]
                {
                    g.Key.Incoming ? "in" : "out", Name(g.Key.Counterparty), W(g.Key.Counterparty) is { } w && w.Role != Role.Buyer ? RoleName(w.Role) : "", $"{g.Count()}",
                    $"{g.Sum(t => t.Amount):#,0.###}", g.Key.Asset, Fmt.Date(g.Min(t => t.Time)), Fmt.Date(g.Max(t => t.Time)),
                }));
            var chunks = Stats.Levels(flows.Where(t => !t.Incoming && t.Asset == "SOL" && t.Amount >= 1).Select(t => t.Amount), 0.01, 3, 0.1);
            if (chunks.Count > 0) md.Bullet($"Repeated outgoing amounts: {string.Join(", ", chunks.Select(c => $"{c.Center:0.##} SOL ×{c.Count}"))} (fixed-size withdrawals).");
        }

        md.H3("Graph");
        md.P("Funding and transfer links of the cluster (full graph in `graph.dot`).");
        md.Line("```mermaid").Line(Graph.Mermaid(inv, clusterSet)).Line("```").Line();
    }

    // ------------------------------------------------------------------ 8. tool

    void Tool()
    {
        md.H2("8. The launcher tool");
        if (inv.ToolFeeRecipients.Count == 0)
        {
            md.P("No recurring payment in the creation transactions, so no launcher fee wallet was identified (the dev may run its own code or a tool without per-launch fees).");
            return;
        }
        md.P($"Fee wallet(s): {string.Join(", ", inv.ToolFeeRecipients.Select(r => Name(r)))}. A fixed payment in every launch is how a launcher tool charges its users.");
        if (inv.Tool is not { } t) { md.P("_Fee wallet not traced (--no-tool-trace)._"); return; }

        var launchers = t.Payers.Where(p => p.Launches > 0).ToList();
        int otherLaunchers = launchers.Count(p => p.Wallet != inv.Dev);
        md.Bullet($"{t.TxCount:N0} transactions downloaded{(t.Complete ? " (complete history)" : $" (capped at --tool-max-tx {inv.Options.ToolMaxTx:N0})")}.");
        md.Bullet($"{t.Payers.Count:N0} wallets paid it; **{launchers.Count:N0} launched tokens** in the same transactions ({otherLaunchers} besides this dev). " +
                  (launchers.Count <= 5 ? "So few users means a **private tool**, most likely run by the same operator: the wallets below are its other or earlier dev wallets." :
                   "Many independent users means a **commercial/shared launcher**; the payers below are its customers, not necessarily the same operator."));
        if (t.Funding is { } f) md.Bullet($"Fee wallet first funded by {Name(f.Funder!)} ({f.Sol:0.###} SOL, {Fmt.Time(f.Time ?? default)}): likely the tool's author.");

        md.Table(new[] { "Wallet", " Launches", " Payments", " Fees paid", "First", "Last", "Role here" },
            t.Payers.OrderByDescending(p => p.Launches).ThenByDescending(p => p.Sol).Take(25).Select(p => new[]
            {
                Name(p.Wallet), $"{p.Launches:N0}", $"{p.Payments:N0}", $"{p.Sol:0.###}", Fmt.Date(p.First), Fmt.Date(p.Last),
                p.Wallet == t.Funding?.Funder ? "funded the fee wallet" : RoleName(W(p.Wallet)?.Role),
            }));
        var outs = t.Outflows.GroupBy(x => x.Counterparty).OrderByDescending(g => g.Sum(x => x.Amount)).Take(8).ToList();
        if (outs.Count > 0)
            md.Table(new[] { "Fees sent to", " Count", " SOL" }, outs.Select(g => new[] { Name(g.Key), $"{g.Count()}", $"{g.Sum(x => x.Amount):#,0.###}" }));
    }

    // ------------------------------------------------------------------ 9. economics

    void Economics()
    {
        md.H2("9. Economics");
        var ls = _launches;
        double spent = ls.Sum(l => l.DevSpentSol), received = ls.Sum(l => l.DevReceivedSol);
        double toolFees = ls.Sum(l => l.Payments.Where(p => inv.ToolFeeRecipients.Contains(p.To)).Sum(p => p.Sol));
        double tips = ls.Sum(l => l.JitoTipSol);
        double creator = CreatorFees();
        md.Table(new[] { "Dev wallet (analysed launches, full history)", " SOL" }, new[]
        {
            new[] { "Spent on its own buys (incl. fees, launch costs)", Fmt.Sol(spent) },
            new[] { "Received from selling", Fmt.Sol(received) },
            new[] { "**Trading result**", $"**{Fmt.SSol(received - spent)}**{Usd(received - spent)}" },
            new[] { "Creator fees collected (whole history)", Fmt.SSol(creator) },
            new[] { "**Total**", $"**{Fmt.SSol(received - spent + creator)}**{Usd(received - spent + creator)}" },
            new[] { "Launcher fees paid (included in spent)", Fmt.Sol(toolFees) },
            new[] { "Jito tips paid at launch (included in spent)", Fmt.Sol(tips) },
        });

        var clusterSet = new HashSet<string>(_cluster.Where(w => w.Role == Role.Operator).Select(w => w.Address));
        double clusterNet = ls.Sum(l => l.Market!.Trades.Where(t => clusterSet.Contains(t.Wallet)).Sum(t => t.NetSol));
        var ext = ExternalFlows();
        md.Table(new[] { "Inside the downloaded trading windows", " SOL" }, new[]
        {
            new[] { "Dev", Fmt.SSol(ls.Sum(l => l.Market!.Trades.Where(t => t.Wallet == inv.Dev).Sum(t => t.NetSol))) },
            new[] { "Operator wallets (confirmed)", Fmt.SSol(clusterNet) },
            new[] { "Outside wallets: bought", Fmt.Sol(ext.Bought) },
            new[] { "Outside wallets: sold", Fmt.Sol(ext.Sold) },
            new[] { "**Outside wallets: net**", $"**{Fmt.SSol(ext.Sold - ext.Bought)}**" },
        });
        md.P("Window figures only count trades in each token's downloaded window; positions still open count as spent. The dev's own figures above come from its full history.");

        md.H3("By day");
        md.Table(new[] { "Date", " Launches", " Dev PnL", " Outside net", " Median peak mcap" },
            ls.GroupBy(l => l.Time.UtcDateTime.Date).OrderBy(g => g.Key).Select(g => new[]
            {
                g.Key.ToString("yyyy-MM-dd"), $"{g.Count()}", Fmt.SSol(g.Sum(l => l.DevPnlSol)),
                Fmt.SSol(g.Sum(l => l.Market!.Trades.Where(t => IsOutside(t.Wallet)).Sum(t => t.NetSol))), Fmt.Sol(Stats.Median(g.Select(l => l.Market!.PeakMcapSol))),
            }));
    }

    bool IsOutside(string wallet) => W(wallet) is not { IsCluster: true };

    (double Bought, double Sold) ExternalFlows()
    {
        double b = 0, s = 0;
        foreach (var t in _launches.SelectMany(l => l.Market!.Trades).Where(t => IsOutside(t.Wallet)))
            if (t.Side == Side.Buy) b += -t.NetSol; else s += t.NetSol;
        return (b, s);
    }

    double ExternalBuy(Launch l) => l.Market!.Buys.Where(t => IsOutside(t.Wallet)).Sum(t => t.SolValue);

    double CreatorFees() => inv.DevHistory.Transfers.Where(t => t.Kind == "creator-fee").Sum(t => t.Amount);

    // ------------------------------------------------------------------ 10. coverage

    void Coverage()
    {
        md.H2("10. Data coverage and limits");
        var h = inv.DevHistory;
        md.Bullet($"Dev history: {h.TxCount:N0} transactions, {(h.Complete ? "complete" : "partial")}.");
        md.Bullet($"Tokens: {inv.AllLaunches.Count:N0} created, {_launches.Count:N0} analysed with up to {inv.Options.TokenTx} transactions each ({_launches.Sum(l => l.Market!.TxCount):N0} transactions, {_launches.Sum(l => l.Market!.Trades.Count):N0} trades).");
        md.Bullet($"Wallet profiles: {inv.Wallets.Count:N0}; first funders looked up: {inv.Fundings.Count:N0}; full operator histories: {inv.DeepHistories.Count}.");
        var quotes = inv.Pricing.Quotes.Where(q => !Known.StableMints.Contains(q)).ToList();
        if (quotes.Count > 0)
            md.Bullet($"Quote tokens valued in SOL: {string.Join(", ", quotes.Select(q => $"{inv.Pricing.Symbol(q)} ({inv.Pricing.ObservedPoints(q):N0} observed swaps{(inv.Pricing.HasFallback(q) ? ", current price fallback" : "")})"))}. Without observed swaps, historical values use today's price.");
        md.Bullet(inv.IdentityAvailable ? "Exchange/entity labels from the Helius Wallet Identity API." : "No exchange labels (needs a paid Helius plan). A shared funder may be an exchange hot wallet: check it on Solscan and add it to labels.csv.");
        if (inv.Client is not null) md.Bullet($"Helius usage this run: {inv.Client.Calls:N0} requests, ~{inv.Client.Credits:N0} credits.");
        md.Bullet("Off-chain signals (Telegram groups, private tool settings, KOL deals) are not visible on-chain. Roles are inferred from evidence listed per wallet; treat \"likely operator\" as a lead, not proof.");
    }

    static string Shorten(string s) => AddressPattern().Replace(s, m => Fmt.Short(m.Value));

    [GeneratedRegex(@"[1-9A-HJ-NP-Za-km-z]{32,44}")] private static partial Regex AddressPattern();
}
