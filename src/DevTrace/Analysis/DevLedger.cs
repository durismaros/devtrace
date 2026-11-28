namespace DevTrace.Analysis;

/// <summary>
/// The dev's own money per launch: launch costs, the dev buy (including buys paid through a routing wallet)
/// and the full-history result of each token.
/// </summary>
static class DevLedger
{
    /// <summary>A separate payment within this many seconds of a launch belongs to that launch.</summary>
    const double NearLaunchSeconds = 5;
    const double FeeMaxMedianSol = 0.1;
    const double RoutingMinMedianSol = 0.5;
    const double RoutingMinNearShare = 0.6;

    /// <summary>Minimum recurrence for a recipient to count as part of the launch routine.</summary>
    static int Recurring(int launches) => Math.Max(3, Math.Min(10, (int)Math.Ceiling(launches * 0.02)));

    /// <summary>
    /// Classifies wallets the dev pays around launches. Small, recurring payments inside creation transactions are
    /// launcher fees (vanity fee addresses rotate, so each may get only a few percent of launches). Large payments
    /// that line up with launches, inside or right next to the creation transaction, pay for the dev buy through a routing wallet.
    /// </summary>
    public static List<LaunchPaymentRecipient> ClassifyRecipients(IReadOnlyList<Launch> launches, IEnumerable<Transfer> devTransfers)
    {
        if (launches.Count == 0) return new();
        var times = launches.Select(l => l.Time.ToUnixTimeSeconds()).OrderBy(t => t).ToArray();
        var inTx = launches.SelectMany(l => l.Payments).GroupBy(p => p.To).ToDictionary(g => g.Key, g => g.Select(p => p.Sol).ToList());
        var separate = devTransfers.Where(t => !t.Incoming && t.IsPlainTransfer && t.Asset == "SOL").GroupBy(t => t.Counterparty)
            .ToDictionary(g => g.Key, g => g.ToList());

        int recurring = Recurring(launches.Count);
        var result = new List<LaunchPaymentRecipient>();
        foreach (var address in inTx.Keys.Union(separate.Keys))
        {
            var inside = inTx.GetValueOrDefault(address) ?? new();
            var outside = separate.GetValueOrDefault(address) ?? new();
            int near = outside.Count(t => Nearest(times, t.Time.ToUnixTimeSeconds()) <= NearLaunchSeconds);
            int total = inside.Count + outside.Count;
            if (inside.Count + near < recurring) continue;

            var amounts = inside.Concat(outside.Select(t => t.Amount)).ToList();
            double median = Stats.Median(amounts);
            var kind = inside.Count >= recurring && Stats.Median(inside) <= FeeMaxMedianSol ? PaymentKind.LauncherFee
                : median >= RoutingMinMedianSol && (inside.Count + near) / (double)total >= RoutingMinNearShare ? PaymentKind.BuyRouting
                : PaymentKind.Other;
            result.Add(new LaunchPaymentRecipient(address, kind, inside.Count, near, total, amounts.Sum(), median));
        }
        return result.OrderBy(r => r.Kind).ThenByDescending(r => r.InCreateTx + r.NearLaunch).ToList();
    }

    /// <summary>
    /// Fills dev buy, routed buy and the dev's result per token from its full history.
    /// Returns the dev's trades in tokens it did not create.
    /// </summary>
    public static List<Trade> Apply(IReadOnlyList<Launch> launches, WalletHistory devHistory, Pricing pricing, IReadOnlyCollection<LaunchPaymentRecipient> recipients)
    {
        var routers = recipients.Where(r => r.Kind == PaymentKind.BuyRouting).Select(r => r.Address).ToHashSet();
        var byMint = launches.ToDictionary(l => l.Mint);

        foreach (var l in launches)
        {
            // Dev buy = SOL out minus network fee, non-routing payments, tips and rent, minus quote tokens kept (e.g. leftover PUMP).
            double leftover = l.OtherLegs.Sum(kv => (pricing.SolPer(kv.Key, l.Time) ?? 0) * kv.Value);
            double fees = l.Payments.Where(p => !routers.Contains(p.To)).Sum(p => p.Sol);
            l.RoutedBuySol = l.Payments.Where(p => routers.Contains(p.To)).Sum(p => p.Sol);
            l.DevBuySol = Math.Max(0, -l.DevSolChange - l.NetworkFeeSol - fees - l.JitoTipSol - l.RentSol - leftover);
            l.DevRoutedOutsideTradesSol = 0;
            l.DevSpentSol = 0;
            l.DevReceivedSol = 0;
            l.DevSells = 0;
        }

        // Routed buys paid in a separate transaction: attribute each to the nearest launch.
        if (routers.Count > 0 && launches.Count > 0)
        {
            var ordered = launches.OrderBy(l => l.Time).ToList();
            var times = ordered.Select(l => l.Time.ToUnixTimeSeconds()).ToArray();
            foreach (var t in devHistory.Transfers.Where(t => !t.Incoming && t.IsPlainTransfer && routers.Contains(t.Counterparty)))
            {
                int i = NearestIndex(times, t.Time.ToUnixTimeSeconds());
                if (i < 0 || Math.Abs(times[i] - t.Time.ToUnixTimeSeconds()) > NearLaunchSeconds) continue;
                var l = ordered[i];
                l.RoutedBuySol += t.Amount;
                l.DevRoutedOutsideTradesSol += t.Amount;
                l.DevBuySol += t.Amount;
            }
        }

        var other = new List<Trade>();
        foreach (var leg in devHistory.Legs)
        {
            if (pricing.Quotes.Contains(leg.Mint) || pricing.Value(leg, out _) is not Trade t) continue;
            if (byMint.TryGetValue(leg.Mint, out var l))
            {
                if (t.Side == Side.Buy) l.DevSpentSol += -t.NetSol;
                else { l.DevReceivedSol += t.NetSol; l.DevSells++; }
            }
            else other.Add(t);
        }
        return other;
    }

    static double Nearest(long[] sorted, long ts)
    {
        int i = NearestIndex(sorted, ts);
        return i < 0 ? double.PositiveInfinity : Math.Abs(sorted[i] - ts);
    }

    static int NearestIndex(long[] sorted, long ts)
    {
        if (sorted.Length == 0) return -1;
        int i = Array.BinarySearch(sorted, ts);
        if (i >= 0) return i;
        i = ~i;
        if (i == 0) return 0;
        if (i == sorted.Length) return sorted.Length - 1;
        return ts - sorted[i - 1] <= sorted[i] - ts ? i - 1 : i;
    }
}
