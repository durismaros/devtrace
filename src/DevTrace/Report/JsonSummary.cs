using System.Text.Encodings.Web;
using System.Text.Json;
using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Report;

/// <summary>
/// summary.json: the headline results in a stable, machine-readable form (for scripts, dashboards or comparing devs).
/// SOL amounts are numbers; values that could not be computed are null.
/// </summary>
static class JsonSummary
{
    public const int SchemaVersion = 1;

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Build(Investigation inv, DateTimeOffset generated)
    {
        var e = inv.Economics;
        var all = inv.AllLaunches;
        var analysed = inv.Analyzed.Where(l => l.Market is not null).ToList();
        string[] Of(Role r) => inv.Wallets.Values.Where(w => w.Role == r).OrderByDescending(w => w.Score).ThenBy(w => w.Address, StringComparer.Ordinal).Select(w => w.Address).ToArray();
        var funding = inv.Funding.Of(inv.Dev);
        var source = inv.Sources.GetValueOrDefault(inv.Dev);

        var summary = new
        {
            schemaVersion = SchemaVersion,
            tool = new { name = "DevTrace", version = DevTrace.Options.Version },
            generatedUtc = generated.UtcDateTime,
            dev = inv.Dev,
            history = new { transactions = inv.DevHistory.TxCount, complete = inv.DevHistory.Complete, capped = inv.DevHistory.Capped, first = Utc(inv.DevHistory.First), last = Utc(inv.DevHistory.Last) },
            funding = funding is null ? null : new
            {
                funder = funding.Funder,
                funderLabel = inv.Labels.Get(funding.Funder),
                sol = N(funding.Sol),
                time = Utc(funding.Time),
                realSource = source?.Source,
                realSourceLabel = inv.Labels.Get(source?.Source),
                relays = source?.Relays ?? Array.Empty<string>(),
            },
            launches = new
            {
                total = all.Count,
                analysed = analysed.Count,
                completeWindows = analysed.Count(l => l.Market!.WindowComplete),
                first = all.Count > 0 ? all[0].Time.UtcDateTime : (DateTime?)null,
                last = all.Count > 0 ? all[^1].Time.UtcDateTime : (DateTime?)null,
                launchpads = Stats.Top(all.Select(l => Known.ProgramName(l.Launchpad)), 5).Select(x => new { name = x.Key, launches = x.Count }),
                medianDevBuySol = N(Stats.Median(all.Select(l => l.DevBuySol))),
                medianPeakMcapSol = N(Stats.Median(analysed.Select(l => l.Market!.PeakMcapSol))),
                migrated = analysed.Count(l => l.Market!.Migrated),
                devProfitableShare = N(analysed.Count == 0 ? double.NaN : analysed.Count(l => l.DevPnlSol > 0) / (double)analysed.Count),
            },
            cluster = new
            {
                bundlers = Of(Role.Bundler),
                support = Of(Role.Support),
                operators = Of(Role.Operator),
                likelyOperators = Of(Role.LikelyOperator),
                recurringBots = inv.Wallets.Values.Count(w => w.Role == Role.RecurringBot),
                coSignedPairs = inv.CoSigns.Pairs.Count,
            },
            economics = new
            {
                totalSol = N(e.Total),
                tradingResultSol = N(e.TradingResult),
                otherTokensResultSol = N(e.OtherTokensResult),
                creatorFeesSol = N(e.CreatorFees),
                rewardsSol = N(e.Rewards),
                devSpentSol = N(e.DevSpent),
                devReceivedSol = N(e.DevReceived),
                routedOutsideTradesSol = N(e.RoutedOutsideTrades),
                launcherFeesSol = N(e.LauncherFees),
                jitoTipsSol = N(e.JitoTips),
                balance = e.Balance is { } b ? new { sol = N(b.Sol), at = b.At.UtcDateTime } : null,
                impliedTradingResultSol = N(e.ImpliedTradingResult),
                reconciliationGapSol = N(e.ReconciliationGap),
                windows = new { complete = Groups(e.CompleteWindows), all = Groups(e.AllWindows) },
                support = e.SupportWallets == 0 ? null : new
                {
                    wallets = e.SupportWallets,
                    lossRate = N(e.SupportLossRate),
                    buysSol = N(e.SupportBuysAll),
                    estimatedLossSol = N(e.EstimatedSupportLoss),
                    refillsSol = N(e.SupportRefills),
                },
            },
            launcher = inv.ToolFeeRecipients.Count == 0 ? null : new
            {
                feeWallets = inv.ToolFeeRecipients.OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                traced = inv.Tool is not null,
                isPrivate = inv.Tool?.IsPrivate,
                launchingWallets = inv.Tool?.Launchers.Count(),
                topFiveShare = inv.Tool is { } t ? N(t.TopFiveShare) : null,
                feesReturnToDev = inv.Tool?.ReturnsToDev.Select(r => new { via = r.Via, fromFeeWalletSol = N(r.FromFeeWalletSol), toDevSol = N(r.ToDevSol) }),
            },
            helius = inv.Client is { } c ? new { requests = c.Calls, credits = c.Credits } : null,
        };
        return JsonSerializer.Serialize(summary, Options);
    }

    static object[] Groups(IEnumerable<GroupNet> groups) =>
        groups.Select(g => (object)new { group = g.Group, wallets = g.Wallets, boughtSol = N(g.Bought), soldSol = N(g.Sold), netSol = N(g.Net), unbackedSol = N(g.Unbacked), netWithoutUnbackedSol = N(g.BackedNet) }).ToArray();

    /// <summary>JSON has no NaN/Infinity: those become null. Values are rounded to the lamport.</summary>
    static double? N(double? v) => v is { } d && double.IsFinite(d) ? Math.Round(d, 9) : null;

    static DateTime? Utc(DateTimeOffset? t) => t is { } v && v.ToUnixTimeSeconds() > 0 ? v.UtcDateTime : null;
}
