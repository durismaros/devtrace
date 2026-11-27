using System.Text.RegularExpressions;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void TokenSelection()
    {
        md.H2("4. How the tokens are chosen");
        var ls = _launches.Where(l => l.Meta is not null).ToList();
        if (ls.Count == 0) { md.P("_No metadata._"); return; }
        int n = ls.Count;

        var names = ls.Select(l => (l.Name ?? "").Trim()).ToList();
        var dupNames = names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1).OrderByDescending(x => x.Count()).Take(10).ToList();
        md.Bullet($"Names: {names.Distinct(StringComparer.OrdinalIgnoreCase).Count():N0} distinct out of {n:N0}; ticker equals the name in {Share(ls.Count(l => string.Equals(l.Symbol, l.Name, StringComparison.OrdinalIgnoreCase)), n)}; " +
                  $"all-caps tickers {Share(ls.Count(l => l.Symbol is { Length: > 0 } s && s == s.ToUpperInvariant()), n)}; non-ASCII/emoji in {Share(ls.Count(l => (l.Name ?? "").Any(c => c > 127)), n)}; median name length {Stats.Median(names.Select(x => (double)x.Length)):0}.");
        if (dupNames.Count > 0) md.Bullet($"Re-used names: {string.Join(", ", dupNames.Select(d => $"\"{Fmt.Cell(d.Key)}\" ×{d.Count()}"))}.");
        var words = ls.SelectMany(l => WordSplit().Split((l.Name ?? "") + " " + (l.Symbol ?? "")).Where(w => w.Length >= 3).Select(w => w.ToLowerInvariant())).Where(w => !StopWords.Contains(w));
        md.Bullet($"Most common words: {string.Join(", ", Stats.Top(words, 15).Select(x => $"{x.Key} ({x.Count})"))}.");

        md.H3("Metadata & socials");
        md.Bullet($"Off-chain metadata loaded for {ls.Count(l => l.Meta!.OffChainLoaded):N0}/{n:N0} tokens.");
        md.Bullet($"Created on (metadata `createdOn`): {Join(Stats.Top(ls.Select(l => l.Meta!.CreatedOn ?? "(none)"), 4))}.");
        md.Bullet($"Metadata host: {Join(Stats.Top(ls.Select(l => Host(l.Uri)), 4))}. Image host: {Join(Stats.Top(ls.Select(l => Host(l.Meta!.Image)), 3))}.");
        md.Bullet($"X/Twitter link: {Share(ls.Count(l => l.Meta!.X is not null), n)} ({Join(Stats.Top(ls.Where(l => l.Meta!.X is not null).Select(l => l.Meta!.X!.Kind), 5))}). " +
                  $"Telegram: {Share(ls.Count(l => l.Meta!.Telegram is not null), n)}. Website: {Share(ls.Count(l => l.Meta!.Website is not null), n)}.");
        var domains = Stats.Top(ls.Select(l => Host(l.Meta!.Website)).Where(h => h != "(none)"), 8);
        if (domains.Count > 0) md.Bullet($"Website domains: {Join(domains)}.");

        var lags = TweetLags(ls).Select(x => x.Lag).ToList();
        if (lags.Count >= 5)
        {
            var d = Stats.Of(lags);
            md.Bullet($"**Post → launch delay** ({lags.Count} tokens linking a specific post): median {Fmt.Dur(d.P50)}, 25% within {Fmt.Dur(d.P25)}, {Share(lags.Count(x => x <= 300), lags.Count)} within 5 minutes. " +
                      (d.P50 <= 900 ? "Tokens are launched on fresh posts: the tool watches X and turns new posts into tokens." : "Posts are usually not fresh, so this is not post-sniping."));
        }
        XAccounts(ls);

        var images = ls.Select(l => l.Meta!.Image).OfType<string>().GroupBy(x => x).Where(x => x.Count() > 1).ToList();
        var uris = ls.Select(l => l.Uri).OfType<string>().GroupBy(x => x).Where(x => x.Count() > 1).ToList();
        var descs = ls.Select(l => l.Meta!.Description).Where(x => !string.IsNullOrWhiteSpace(x)).GroupBy(x => x!).Where(x => x.Count() > 1).OrderByDescending(x => x.Count()).ToList();
        md.Bullet($"Re-use: {images.Count} images used more than once ({images.Sum(x => x.Count())} tokens), {uris.Count} metadata URIs re-used, {descs.Count} descriptions re-used.");
        if (descs.Count > 0) md.Bullet($"Most re-used description: \"{Fmt.Cell(descs[0].Key)}\" ×{descs[0].Count()}.");
        md.Bullet($"Empty description: {Share(ls.Count(l => string.IsNullOrWhiteSpace(l.Meta!.Description)), n)}.");

        md.H3("What pays off for the dev");
        md.P("Median dev result and outside demand per token, by token feature. Shows what the tool optimises for.");
        var groups = new List<(string Feature, Func<Launch, string> Key)>
        {
            ("X link", l => l.Meta!.X?.Kind ?? "none"),
            ("Website", l => l.Meta!.Website is null ? "no" : "yes"),
            ("Quote", l => l.Quote),
            ("Dev buy", l => l.DevBuySol < 2 ? "< 2 SOL" : l.DevBuySol < 6 ? "2–6 SOL" : l.DevBuySol < 10 ? "6–10 SOL" : "≥ 10 SOL"),
            ("Created on", l => l.Meta!.CreatedOn ?? "(none)"),
        };
        var rows = new List<string[]>();
        foreach (var (feature, key) in groups)
            foreach (var grp in ls.GroupBy(key).Where(x => x.Count() >= 3).OrderByDescending(x => x.Count()).Take(5))
            {
                var list = grp.ToList();
                rows.Add(new[]
                {
                    feature, Fmt.Cell(grp.Key), $"{list.Count:N0}", Fmt.SSol(Stats.Median(list.Select(l => l.DevPnlSol))), Share(list.Count(l => l.DevPnlSol > 0), list.Count),
                    Fmt.Sol(Stats.Median(list.Select(ExternalBuy))), Fmt.Sol(Stats.Median(list.Select(l => l.Market!.PeakMcapSol))),
                });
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

    /// <summary>
    /// Per X account: a launch within a second of the post means the poster and the launcher act together (own account);
    /// a delay of seconds to minutes means someone else's post is being turned into a token.
    /// </summary>
    void XAccounts(List<Launch> ls)
    {
        var byHandle = TweetLags(ls).Where(x => x.Handle is not null).GroupBy(x => x.Handle!.ToLowerInvariant())
            .Select(g => (Handle: g.Key, Lags: g.Select(x => x.Lag).ToList()))
            .OrderByDescending(x => x.Lags.Count).Take(15).ToList();
        var profiles = Stats.Top(ls.Where(l => l.Meta!.X is { Kind: "profile" }).Select(l => "@" + l.Meta!.X!.Handle!.ToLowerInvariant()), 8);
        if (byHandle.Count == 0 && profiles.Count == 0) return;

        md.H3("X accounts behind the launches");
        if (byHandle.Count > 0)
            md.Table(new[] { "Account", " Tokens", " Median post → launch", " Within 1 s", "Reading" }, byHandle.Select(x =>
            {
                double sync = x.Lags.Count(l => Math.Abs(l) <= 1) / (double)x.Lags.Count;
                double median = Stats.Median(x.Lags);
                string reading = sync >= 0.5 ? "own account: posts and launches together"
                    : median is >= 3 and <= 120 ? "sniped: fresh posts turned into tokens"
                    : "referenced";
                return new[] { $"[@{x.Handle}](https://x.com/{x.Handle})", $"{x.Lags.Count}", Fmt.Dur(median), Fmt.Pct(sync), reading };
            }));
        if (profiles.Count > 0) md.Bullet($"Profile links (no specific post): {string.Join(", ", profiles.Select(p => $"{p.Key} ({p.Count})"))}.");
    }

    static IEnumerable<(string? Handle, double Lag)> TweetLags(IEnumerable<Launch> ls) =>
        ls.Where(l => l.Meta?.X?.TweetTime is not null)
          .Select(l => (l.Meta!.X!.Handle, Lag: (l.Time - l.Meta.X.TweetTime!.Value).TotalSeconds))
          .Where(x => x.Lag > -600);

    string TweetLagSentence()
    {
        var lags = TweetLags(_launches).Select(x => x.Lag).ToList();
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
}
