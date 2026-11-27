using System.Collections.Concurrent;
using DevTrace.Analysis;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Collect;

/// <summary>The first transactions of one launch token, reduced to what the analysis needs.</summary>
sealed class TokenWindow
{
    public required string Mint { get; init; }
    /// <summary>Signer balance changes of the token, in block order.</summary>
    public List<Leg> Legs { get; init; } = new();
    public int TxCount { get; init; }
    /// <summary>The download reached the end of the token's history.</summary>
    public bool Complete { get; init; }
    public List<CoSignObs> CoSigned { get; init; } = new();
}

/// <summary>Downloads (or reads cached) the launch window of every analysed token.</summary>
sealed class TokenWindows(HistoryFetcher fetcher, int concurrency)
{
    public Dictionary<string, TokenWindow> ByMint { get; } = new();
    /// <summary>Exchange rates of other tokens (quote candidates) seen in the windows.</summary>
    public List<PricePoint> PricePoints { get; } = new();

    public TokenWindow? Get(string mint) => ByMint.GetValueOrDefault(mint);

    public async Task FetchAsync(IReadOnlyList<Launch> launches, int txPerToken)
    {
        int done = 0;
        var windows = new ConcurrentDictionary<string, TokenWindow>();
        var points = new ConcurrentBag<PricePoint>();
        var tracked = launches.Select(l => l.Mint).ToHashSet();
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));

        await Task.WhenAll(launches.Select(async launch =>
        {
            await gate.WaitAsync();
            try
            {
                var cache = await fetcher.FetchHeadAsync(launch.Mint, txPerToken);
                var legs = new List<Leg>();
                var coSigned = new List<CoSignObs>();
                foreach (var raw in cache.Lines)
                {
                    var tx = ParsedTx.Decode(raw);
                    if (tx is null || tx.Failed) continue;
                    legs.AddRange(Extract.Legs(tx, m => m == launch.Mint));
                    coSigned.AddRange(Extract.CoSigners(tx));
                    foreach (var p in Extract.PricePoints(tx, tracked.Contains)) points.Add(p);
                }
                windows[launch.Mint] = new TokenWindow
                {
                    Mint = launch.Mint,
                    Legs = legs.OrderBy(l => l.Slot).ThenBy(l => l.Index).ThenBy(l => l.Signature, StringComparer.Ordinal).ThenBy(l => l.Wallet, StringComparer.Ordinal).ToList(),
                    TxCount = cache.Count,
                    Complete = cache.Meta.HeadExhausted || cache.Meta.Complete,
                    CoSigned = coSigned,
                };
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                Log.Warn($"Token {Fmt.Short(launch.Mint)}: {ex.Message}");
            }
            finally
            {
                gate.Release();
                Log.Progress("token windows", Interlocked.Increment(ref done), launches.Count);
            }
        }));

        foreach (var (k, v) in windows) ByMint[k] = v;
        PricePoints.AddRange(points);
    }
}
