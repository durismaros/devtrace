using System.Collections.Concurrent;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Analysis;

/// <summary>Short description of one transaction, for the "how it started" timeline.</summary>
sealed record TxSummary(string Signature, long Slot, int Index, DateTimeOffset Time, string What);

/// <summary>Everything extracted from one wallet's full history.</summary>
sealed class WalletHistory
{
    public required string Address { get; init; }
    public int TxCount { get; init; }
    public bool Complete { get; init; }
    public bool Capped { get; init; }
    public List<Launch> Launches { get; init; } = new();
    /// <summary>The wallet's own token balance changes (all mints except SOL/stablecoins).</summary>
    public List<Leg> Legs { get; init; } = new();
    public List<Transfer> Transfers { get; init; } = new();
    public List<PricePoint> PricePoints { get; init; } = new();
    public List<TxSummary> Earliest { get; init; } = new();
    public Funding? FirstFunding { get; init; }
    /// <summary>Transactions this wallet signed together with other wallets.</summary>
    public List<CoSignObs> CoSigned { get; init; } = new();
    public DateTimeOffset? First { get; init; }
    public DateTimeOffset? Last { get; init; }

    /// <summary>Decodes a cached history in parallel without keeping the raw transactions in memory.</summary>
    public static WalletHistory Digest(TxCache cache, string wallet, bool findLaunches)
    {
        var launches = new ConcurrentBag<Launch>();
        var legs = new ConcurrentBag<Leg>();
        var transfers = new ConcurrentBag<Transfer>();
        var points = new ConcurrentBag<PricePoint>();
        var summaries = new ConcurrentBag<TxSummary>();
        var fundings = new ConcurrentBag<(long Slot, int Index, Funding Funding)>();
        var coSigned = new ConcurrentBag<CoSignObs>();

        Parallel.ForEach(cache.Lines, raw =>
        {
            var tx = ParsedTx.Decode(raw);
            if (tx is null || tx.Failed) return;
            var txLaunches = findLaunches ? Extract.Launches(tx, wallet).ToList() : new List<Launch>();
            foreach (var l in txLaunches) launches.Add(l);
            var txLegs = Extract.Legs(tx, m => m != Known.Wsol && !Known.StableMints.Contains(m), wallet).ToList();
            foreach (var l in txLegs) legs.Add(l);
            var txTransfers = Extract.Transfers(tx, wallet).ToList();
            foreach (var t in txTransfers) transfers.Add(t);
            foreach (var p in Extract.PricePoints(tx, _ => false)) points.Add(p);
            summaries.Add(new TxSummary(tx.Signature, tx.Slot, tx.Index, tx.Time, Describe(tx, wallet, txLaunches, txLegs, txTransfers)));
            if (Extract.FirstFunding(new[] { tx }, wallet) is { } f) fundings.Add((tx.Slot, tx.Index, f));
            foreach (var c in Extract.CoSigners(tx)) coSigned.Add(c);
        });

        var ordered = summaries.OrderBy(s => s.Slot).ThenBy(s => s.Index).ThenBy(s => s.Signature, StringComparer.Ordinal).ToList();
        return new WalletHistory
        {
            Address = wallet,
            TxCount = ordered.Count,
            Complete = cache.Meta.Complete,
            Capped = cache.Meta.Capped,
            Launches = launches.OrderBy(l => l.Slot).ThenBy(l => l.Index).ToList(),
            Legs = legs.OrderBy(l => l.Slot).ThenBy(l => l.Index).ThenBy(l => l.Signature, StringComparer.Ordinal).ToList(),
            Transfers = transfers.OrderBy(t => t.Time).ThenBy(t => t.Signature, StringComparer.Ordinal).ToList(),
            PricePoints = points.ToList(),
            Earliest = ordered.Take(40).ToList(),
            CoSigned = coSigned.ToList(),
            FirstFunding = cache.Meta.Complete ? fundings.OrderBy(f => f.Slot).ThenBy(f => f.Index).Select(f => f.Funding).FirstOrDefault() : null,
            First = ordered.Count > 0 ? ordered[0].Time : null,
            Last = ordered.Count > 0 ? ordered[^1].Time : null,
        };
    }

    static string Describe(ParsedTx tx, string wallet, List<Launch> launches, List<Leg> legs, List<Transfer> transfers)
    {
        if (launches.Count > 0) return $"creates token {launches[0].Symbol ?? Fmt.Short(launches[0].Mint)} ({launches[0].Name}) on {Known.ProgramName(launches[0].Launchpad)}";
        var inc = transfers.Where(t => t.Incoming && t.IsPlainTransfer).ToList();
        var outg = transfers.Where(t => !t.Incoming && t.IsPlainTransfer).ToList();
        if (inc.Count > 0) return $"receives {inc.Sum(t => t.Amount):0.####} {inc[0].Asset} from {inc[0].Counterparty}";
        if (outg.Count > 0) return $"sends {outg.Sum(t => t.Amount):0.####} {outg[0].Asset} to {outg[0].Counterparty}";
        if (transfers.Any(t => t.Kind == "creator-fee")) return $"collects creator fees {transfers.Where(t => t.Kind == "creator-fee").Sum(t => t.Amount):0.####} SOL";
        if (legs.Count > 0)
        {
            var l = legs[0];
            string verb = l.TokenDelta > 0 ? "buys/receives" : "sells/sends";
            return $"{verb} {Math.Abs(l.TokenDelta):#,0.##} of {Fmt.Short(l.Mint)} (SOL {l.SolDelta:+0.####;-0.####})";
        }
        var programs = tx.TopPrograms.Where(p => !Known.Plumbing.Contains(p)).Select(Known.ProgramName).Distinct().ToList();
        double sol = tx.SolDelta(wallet);
        return programs.Count > 0 ? $"calls {string.Join(", ", programs)} (SOL {sol:+0.####;-0.####})" : $"other (SOL {sol:+0.####;-0.####})";
    }
}
