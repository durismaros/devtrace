using System.Text.RegularExpressions;
using DevTrace.Analysis;

namespace DevTrace.Report;

/// <summary>
/// Builds report.md: what the dev does, how it started, how tokens are chosen, who buys, how wallets link and what
/// it earns. One partial file per section.
/// </summary>
sealed partial class ReportWriter(Investigation inv, DateTimeOffset generated)
{
    readonly Md md = new();
    List<Launch> _launches = new();
    List<WalletProfile> _cluster = new();
    HashSet<string> _confirmed = new();
    double _usdNow = double.NaN;

    public string Build()
    {
        _launches = inv.Analyzed.Where(l => l.Market is not null).ToList();
        _cluster = inv.Wallets.Values.Where(w => w.IsCluster && w.Role != Role.Dev)
            .OrderBy(w => w.Role).ThenByDescending(w => w.Score).ThenByDescending(w => w.BuySol).ToList();
        _confirmed = new HashSet<string>(inv.Wallets.Values.Where(w => w.IsConfirmedCluster).Select(w => w.Address)) { inv.Dev };
        _usdNow = inv.Pricing.UsdPerSol(generated);
        if (inv.Options.SolUsd is { } forced) _usdNow = forced;

        md.H1($"Dev investigation: {inv.Dev}");
        md.P($"{Fmt.Acct(inv.Dev, inv.Dev)} · generated {Fmt.Time(generated)} by DevTrace {DevTrace.Options.Version} · all times UTC" +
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

    // ------------------------------------------------------------------ shared helpers

    string Usd(double sol) => double.IsNaN(_usdNow) || double.IsNaN(sol) ? "" : $" ({Fmt.Usd(sol * _usdNow)})";

    string Name(string a) => a == inv.Dev ? "**DEV**" : Fmt.Acct(a, inv.Labels.Get(a));

    WalletProfile? W(string a) => inv.Wallet(a);

    string RoleOf(string a) => inv.ToolFeeRecipients.Contains(a) ? "launcher fee wallet"
        : inv.PaymentRecipients.FirstOrDefault(r => r.Address == a && r.Kind == PaymentKind.BuyRouting) is not null ? "dev-buy routing"
        : inv.Tool?.ReturnsToDev.Any(r => r.Via == a) == true ? "passes launcher fees to the dev"
        : W(a) is { } w && w.Role != Role.Buyer ? RoleNames.Of(w.Role) : "";

    bool IsOutside(string wallet) => W(wallet) is not { IsCluster: true };

    double ExternalBuy(Launch l) => l.Market!.Buys.Where(t => IsOutside(t.Wallet)).Sum(t => t.SolValue);

    static string Share(int part, int whole) => Fmt.Pct(part / (double)Math.Max(1, whole));

    static string Shorten(string s) => AddressPattern().Replace(s, m => Fmt.Short(m.Value));

    [GeneratedRegex(@"[1-9A-HJ-NP-Za-km-z]{32,44}")] private static partial Regex AddressPattern();
}
