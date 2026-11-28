using System.Collections.Concurrent;
using DevTrace.Analysis;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Collect;

/// <summary>
/// First funders of wallets (cached in funding.json) and their effective source: one-time relay wallets
/// between an exchange or operator wallet and the funded wallet are skipped.
/// </summary>
sealed class FundingTracer(HistoryFetcher fetcher, string cacheDir, int concurrency)
{
    /// <summary>A relay has at most this many transactions in its whole history.</summary>
    const int RelayMaxTx = 6;
    /// <summary>A relay passes the money on within this time of receiving it.</summary>
    static readonly TimeSpan RelayMaxHold = TimeSpan.FromMinutes(15);
    /// <summary>A relay passes on at least this share of what it received.</summary>
    const double RelayMinPassOn = 0.9;
    const int HeadTx = 20;

    readonly string _path = Path.Combine(cacheDir, "funding.json");
    readonly Dictionary<string, Funding?> _fundings = new();
    readonly Dictionary<string, (int TxCount, bool Exhausted)> _heads = new();
    Dictionary<string, Funding?>? _disk;

    public IReadOnlyDictionary<string, Funding?> Fundings => _fundings;
    public Funding? Of(string wallet) => _fundings.GetValueOrDefault(wallet);
    public bool Knows(string wallet) => _fundings.ContainsKey(wallet);

    /// <summary>Records a funding found in a full history (more reliable than the head lookup).</summary>
    public void Seed(string wallet, Funding? funding)
    {
        if (funding is not null) _fundings[wallet] = funding;
    }

    /// <summary>Looks up the first funder of each wallet: cached answer, otherwise its first transactions (online) or its cached head (offline).</summary>
    public async Task LookUpAsync(IEnumerable<string> wallets, string? progressLabel = "first funders")
    {
        _disk ??= Files.ReadJson<Dictionary<string, Funding?>>(_path) ?? new();
        var wanted = wallets.Distinct().ToList();
        var todo = new List<string>();
        foreach (var w in wanted)
        {
            if (_fundings.ContainsKey(w)) continue;
            if (_disk.TryGetValue(w, out var f)) _fundings[w] = f;
            else todo.Add(w);
        }
        if (todo.Count == 0) return;

        int done = 0;
        var found = new ConcurrentDictionary<string, Funding?>();
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        await Task.WhenAll(todo.Select(async w =>
        {
            await gate.WaitAsync();
            try
            {
                var cache = await fetcher.FetchHeadAsync(w, HeadTx);
                // Only the oldest transactions tell who funded a wallet. A cache holding just the newest part of a capped
                // history (e.g. offline, from an earlier deep scan) would name the wrong funder, so it is not used.
                if (cache.Count == 0 || !cache.HasHead) return;
                lock (_heads) _heads[w] = (cache.Count, cache.Meta.HeadExhausted || cache.Meta.Complete);
                var earliest = cache.Lines.Select(ParsedTx.Decode).OfType<ParsedTx>().OrderBy(t => t.Slot).ThenBy(t => t.Index);
                found[w] = Extract.FirstFunding(earliest, w);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { Log.Warn($"Funding of {Fmt.Short(w)}: {ex.Message}"); }
            finally
            {
                gate.Release();
                if (fetcher.Online && progressLabel is not null) Log.Progress(progressLabel, Interlocked.Increment(ref done), todo.Count);
            }
        }));

        foreach (var (k, v) in found) { _fundings[k] = v; _disk[k] = v; }
        if (found.Count > 0) Files.WriteJsonAtomic(_path, _disk);
    }

    /// <summary>Follows first funders upwards from <paramref name="start"/> for <paramref name="depth"/> levels, skipping wallets <paramref name="stop"/> rejects (labelled exchanges).</summary>
    public async Task TraceChainsAsync(IEnumerable<string> start, int depth, Func<string, bool> stop)
    {
        var frontier = start.ToHashSet();
        for (int level = 0; level < depth; level++)
        {
            var funders = frontier.Select(w => Of(w)?.Funder).OfType<string>().Where(f => !Knows(f) && !stop(f)).Distinct().ToList();
            if (funders.Count == 0) break;
            Log.Step($"Funders of funders (level {level + 2}): {funders.Count} wallets");
            await LookUpAsync(funders);
            frontier = funders.ToHashSet();
        }
    }

    /// <summary>Resolves effective sources: looks up the funders of possible relays (up to <paramref name="maxHops"/>) so relays can be skipped.</summary>
    public async Task<Dictionary<string, FundingSource>> ResolveSourcesAsync(IReadOnlyCollection<string> wallets, Func<string, bool> stop, int maxHops = 3)
    {
        var frontier = wallets.ToList();
        for (int hop = 0; hop < maxHops && frontier.Count > 0; hop++)
        {
            var funders = frontier.Select(w => Of(w)?.Funder).OfType<string>().Where(f => !stop(f)).Distinct().ToList();
            await LookUpAsync(funders, progressLabel: null);
            frontier = frontier.Where(w => Of(w)?.Funder is { } f && IsRelay(w, f)).Select(w => Of(w)!.Funder!).Distinct().ToList();
        }
        return wallets.ToDictionary(w => w, Source);
    }

    /// <summary>The wallet's money source after skipping relays (null when the first funder is unknown).</summary>
    public FundingSource Source(string wallet)
    {
        var relays = new List<string>();
        string cur = wallet;
        for (int hop = 0; hop <= 3; hop++)
        {
            if (Of(cur)?.Funder is not { } funder) break;
            if (hop < 3 && IsRelay(cur, funder) && !relays.Contains(funder) && funder != wallet)
            {
                relays.Add(funder);
                cur = funder;
                continue;
            }
            return new FundingSource(wallet, funder, relays);
        }
        return new FundingSource(wallet, null, relays);
    }

    /// <summary>First funders from <paramref name="wallet"/> upwards.</summary>
    public List<Funding> Chain(string wallet, int max = 6)
    {
        var chain = new List<Funding>();
        var seen = new HashSet<string>();
        string? cur = wallet;
        while (cur is not null && chain.Count < max && seen.Add(cur) && Of(cur) is { } f)
        {
            chain.Add(f);
            cur = f.Funder;
        }
        return chain;
    }

    /// <summary>
    /// A relay is a throw-away wallet: tiny history, received money shortly before passing (almost) all of it on.
    /// Needs the relay's own first funding and head; without them the answer is no.
    /// </summary>
    bool IsRelay(string child, string funder)
    {
        if (Of(child) is not { Time: { } childTime } childFunding) return false;
        if (Of(funder) is not { Time: { } relayTime } relayFunding || relayFunding.Sol <= 0) return false;
        if (!Head(funder, out var txCount, out var exhausted) || !exhausted || txCount > RelayMaxTx) return false;
        var hold = childTime - relayTime;
        return hold >= TimeSpan.Zero && hold <= RelayMaxHold && childFunding.Sol / relayFunding.Sol >= RelayMinPassOn;
    }

    bool Head(string address, out int txCount, out bool exhausted)
    {
        lock (_heads)
        {
            if (!_heads.TryGetValue(address, out var h))
            {
                if (!TxCache.Exists(Path.Combine(cacheDir, "tx"), address)) { txCount = 0; exhausted = false; return false; }
                var cache = fetcher.Open(address);
                if (!cache.HasHead) { txCount = 0; exhausted = false; return false; }
                _heads[address] = h = (cache.Count, cache.Meta.HeadExhausted || cache.Meta.Complete);
            }
            (txCount, exhausted) = h;
            return true;
        }
    }
}
