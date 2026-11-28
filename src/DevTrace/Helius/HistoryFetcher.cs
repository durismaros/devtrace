using DevTrace.Util;

namespace DevTrace.Helius;

/// <summary>
/// Downloads transaction history into <see cref="TxCache"/>. Prefers Helius getTransactionsForAddress
/// (10 credits per 100 transactions); if the plan does not offer it, falls back to standard
/// getSignaturesForAddress + getTransaction (1 credit per transaction, slower).
/// Without a client (offline `report` command) it only returns what is cached.
/// </summary>
sealed class HistoryFetcher(HeliusClient? client, string cacheDir, int concurrency)
{
    const int PageSize = 100;
    bool _gtfaAvailable = Environment.GetEnvironmentVariable("HELIUS_NO_GTFA") != "1";
    readonly SemaphoreSlim _fallbackGate = new(Math.Max(1, concurrency));

    public bool Online => client is not null;

    public TxCache Open(string address) => TxCache.Open(cacheDir, address);

    /// <summary>Complete history of a wallet (newest first, resumable, incremental on re-runs).</summary>
    public async Task<TxCache> FetchFullAsync(string address, int maxTx, string label)
    {
        var cache = TxCache.Open(cacheDir, address);
        if (client is null) return cache;

        if (_gtfaAvailable)
        {
            try
            {
                await FullViaGtfaAsync(cache, maxTx, label);
                return cache;
            }
            catch (FeatureUnavailableException ex) { SwitchToFallback(ex); }
        }
        await FullViaSignaturesAsync(cache, maxTx, label);
        return cache;
    }

    /// <summary>First <paramref name="count"/> transactions of an address, oldest first (a token's launch window).</summary>
    public async Task<TxCache> FetchHeadAsync(string address, int count)
    {
        var cache = TxCache.Open(cacheDir, address);
        if (client is null || cache.Meta.Complete || cache.Meta.HeadExhausted || cache.Meta.HeadCount >= count) return cache;

        if (_gtfaAvailable)
        {
            try
            {
                await HeadViaGtfaAsync(cache, count);
                return cache;
            }
            catch (FeatureUnavailableException ex) { SwitchToFallback(ex); }
        }
        await HeadViaSignaturesAsync(cache, count);
        return cache;
    }

    void SwitchToFallback(FeatureUnavailableException ex)
    {
        if (!_gtfaAvailable) return;
        _gtfaAvailable = false;
        Log.Warn($"getTransactionsForAddress is not available ({ex.Message}). Falling back to standard RPC: slower, ~1 credit per transaction.");
    }

    // ---------------------------------------------------------------- getTransactionsForAddress

    async Task FullViaGtfaAsync(TxCache cache, int maxTx, string label)
    {
        // 1) New transactions since the last run (or since an interrupted backfill started).
        if ((cache.Meta.Complete || cache.Meta.BackfillToken is not null) && cache.Meta.NewestSlot > 0)
        {
            long since = cache.Meta.NewestSlot;
            string? token = null;
            int added = 0;
            do
            {
                var page = await client!.GetTransactionsForAddressAsync(cache.Address, false, PageSize, token, slotGreaterThan: since);
                added += cache.Add(page.Transactions);
                token = page.Transactions.Count == 0 ? null : page.NextToken;
            } while (token is not null);
            cache.Save();
            if (added > 0) Log.Info($"{label}: {added:N0} new transactions since last run.");
        }

        // 2) Backfill towards the first transaction.
        if (cache.Meta.Complete) return;
        string? cursor = cache.Meta.BackfillToken;
        cache.Meta.Capped = false;
        while (true)
        {
            if (cache.Count >= maxTx) { cache.Meta.Capped = true; Log.Counter($"{label} history", cache.Count, true); Log.Warn($"{label}: stopped at --max-tx {maxTx:N0}; older history not downloaded."); break; }
            var page = await client!.GetTransactionsForAddressAsync(cache.Address, false, PageSize, cursor);
            cache.Add(page.Transactions);
            cursor = page.NextToken;
            cache.Meta.BackfillToken = cursor;
            if (cursor is null || page.Transactions.Count == 0) { cache.Meta.Complete = true; cache.Meta.BackfillToken = null; }
            cache.Save();
            Log.Counter($"{label} history", cache.Count, cache.Meta.Complete);
            if (cache.Meta.Complete) break;
        }
        cache.Save();
    }

    async Task HeadViaGtfaAsync(TxCache cache, int count)
    {
        string? cursor = cache.Meta.HeadToken;
        while (cache.Meta.HeadCount < count)
        {
            int want = Math.Min(PageSize, count - cache.Meta.HeadCount);
            var page = await client!.GetTransactionsForAddressAsync(cache.Address, true, want, cursor);
            cache.Add(page.Transactions);
            cache.Meta.HeadCount += page.Transactions.Count;
            cursor = page.NextToken;
            cache.Meta.HeadToken = cursor;
            if (cursor is null || page.Transactions.Count < want) { cache.Meta.HeadExhausted = true; break; }
        }
        cache.Save();
    }

    // ---------------------------------------------------------------- standard RPC fallback

    async Task FullViaSignaturesAsync(TxCache cache, int maxTx, string label)
    {
        var sigs = await ListSignaturesAsync(cache.Address, stopAt: cache.Meta.Complete ? cache : null, max: maxTx);
        var missing = sigs.Where(s => !s.Failed && !cache.Contains(s.Signature)).Take(Math.Max(0, maxTx - cache.Count)).Select(s => s.Signature).ToList();
        await DownloadAsync(cache, missing, $"{label} history");
        cache.Meta.Capped = sigs.Count(s => !s.Failed) > maxTx;
        cache.Meta.Complete = !cache.Meta.Capped;
        cache.Save();
    }

    async Task HeadViaSignaturesAsync(TxCache cache, int count)
    {
        var sigs = await ListSignaturesAsync(cache.Address, stopAt: null, max: int.MaxValue);
        var oldestFirst = sigs.Where(s => !s.Failed).OrderBy(s => s.Slot).ToList();
        var head = oldestFirst.Take(count).Select(s => s.Signature).Where(s => !cache.Contains(s)).ToList();
        await DownloadAsync(cache, head, null);
        cache.Meta.HeadCount = Math.Min(count, oldestFirst.Count);
        cache.Meta.HeadExhausted = oldestFirst.Count <= count;
        cache.Save();
    }

    /// <summary>All signatures newest-first; stops early when it reaches a signature already in <paramref name="stopAt"/>.</summary>
    async Task<List<SignatureInfo>> ListSignaturesAsync(string address, TxCache? stopAt, int max)
    {
        var all = new List<SignatureInfo>();
        string? before = null;
        while (true)
        {
            var page = await client!.GetSignaturesAsync(address, before);
            if (page.Count == 0) break;
            foreach (var s in page)
            {
                if (stopAt is not null && stopAt.Contains(s.Signature)) return all;
                all.Add(s);
            }
            if (page.Count < 1000 || all.Count >= max * 2L) break;
            before = page[^1].Signature;
        }
        return all;
    }

    async Task DownloadAsync(TxCache cache, List<string> signatures, string? label)
    {
        int done = 0;
        var buffer = new List<string>();
        var lockObj = new object();
        var tasks = signatures.Select(async sig =>
        {
            await _fallbackGate.WaitAsync();
            try
            {
                string? raw;
                try { raw = await client!.GetTransactionAsync(sig); }
                catch (InvalidOperationException ex) { Log.Warn($"Skipping {sig[..8]}…: {ex.Message}"); raw = null; }
                lock (lockObj)
                {
                    if (raw is not null) buffer.Add(raw);
                    done++;
                    if (buffer.Count >= 200) { cache.Add(buffer); buffer.Clear(); }
                    if (label is not null) Log.Progress(label, done, signatures.Count);
                }
            }
            finally { _fallbackGate.Release(); }
        });
        await Task.WhenAll(tasks);
        cache.Add(buffer);
    }
}
