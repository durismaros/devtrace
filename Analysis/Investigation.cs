using System.Collections.Concurrent;
using System.Text.Json;
using DevTrace.Helius;
using DevTrace.Solana;
using DevTrace.Util;

namespace DevTrace.Analysis;

/// <summary>Wallets paying the launcher's fee wallet (other dev wallets using the same tool).</summary>
sealed record ToolPayer(string Wallet, int Payments, double Sol, int Launches, DateTimeOffset First, DateTimeOffset Last);

sealed class ToolTrace
{
    public required string FeeWallet { get; init; }
    public int TxCount { get; init; }
    public bool Complete { get; init; }
    public List<ToolPayer> Payers { get; init; } = new();
    public List<Transfer> Outflows { get; init; } = new();
    public Funding? Funding { get; init; }
}

/// <summary>
/// Runs the whole investigation of one dev wallet: downloads (or reads cached) data, values every trade,
/// classifies wallets and keeps the results for the report.
/// </summary>
sealed class Investigation(Options opt, HeliusClient? client)
{
    readonly string _cacheDir = Path.Combine(opt.DataDir, "cache");
    HistoryFetcher _fetcher = null!;
    Metadata _metadata = null!;

    public string Dev => opt.Dev;
    public Options Options => opt;
    public HeliusClient? Client => client;
    public WalletHistory DevHistory { get; private set; } = null!;
    public List<Launch> AllLaunches { get; private set; } = new();
    public List<Launch> Analyzed { get; private set; } = new();
    public Pricing Pricing { get; private set; } = new();
    public Dictionary<string, WalletProfile> Wallets { get; private set; } = new();
    public Dictionary<string, Funding?> Fundings { get; } = new();
    public Dictionary<string, WalletHistory> DeepHistories { get; } = new();
    public Dictionary<string, string> Labels { get; } = new();
    public HashSet<string> ToolFeeRecipients { get; private set; } = new();
    public ToolTrace? Tool { get; private set; }
    public List<Trade> DevOtherTrades { get; private set; } = new();
    public bool IdentityAvailable { get; private set; }

    readonly Dictionary<string, List<Leg>> _tokenLegs = new();
    readonly Dictionary<string, (int TxCount, bool Complete)> _tokenWindows = new();
    readonly List<PricePoint> _pricePoints = new();
    Dictionary<string, AssetInfo> _assets = new();

    public async Task RunAsync()
    {
        _fetcher = new HistoryFetcher(client, Path.Combine(_cacheDir, "tx"), opt.Concurrency);
        _metadata = new Metadata(client, _cacheDir, opt.OffChain && client is not null, 8);
        LoadUserLabels();

        // 1. The dev wallet's own history: launches, its trades, transfers, first funding.
        Log.Step($"Dev wallet history {Dev}");
        var devCache = await _fetcher.FetchFullAsync(Dev, opt.MaxTx, "dev");
        if (devCache.Count == 0) throw new InvalidOperationException(client is null ? "Nothing cached for this wallet. Run with 'run' first." : "The wallet has no transactions.");
        DevHistory = WalletHistory.Digest(devCache, Dev, findLaunches: true);
        _pricePoints.AddRange(DevHistory.PricePoints);
        AllLaunches = DevHistory.Launches;
        Log.Info($"{DevHistory.TxCount:N0} transactions, {AllLaunches.Count:N0} tokens created, {DevHistory.Transfers.Count(t => t.IsPlainTransfer):N0} SOL/USD transfers.");
        if (AllLaunches.Count == 0) Log.Warn("No token creations found in this wallet's history. The report will cover its trades and links only.");

        Analyzed = opt.MaxTokens > 0 ? AllLaunches.TakeLast(opt.MaxTokens).ToList() : AllLaunches.ToList();
        PrintEstimate();

        // 2. Token metadata (DAS + off-chain JSON with socials).
        Log.Step("Token metadata");
        _assets = await _metadata.GetAssetsAsync(Analyzed.Select(l => l.Mint).Append(Known.Wsol).Append(Known.Usdc));
        await _metadata.FillAsync(Analyzed, _assets);

        // 3. Early trading window of every token.
        Log.Step($"Trading windows of {Analyzed.Count:N0} tokens (first {opt.TokenTx} transactions each)");
        await FetchTokenWindowsAsync();

        // 4. Quote tokens and prices, then value every trade.
        await SetUpPricingAsync();
        BuildMarkets();
        ToolFeeRecipients = DetectToolFeeRecipients();
        Classify();

        // 5. Who funded the dev and the likely cluster.
        Log.Step("Funding sources");
        var fundingSet = new[] { Dev }.Concat(Wallets.Values.Where(w => w.Role != Role.Dev)
                .Where(w => w.Score >= 2 || w.ShareOfLaunches >= 0.05)
                .OrderByDescending(w => w.Score).ThenByDescending(w => w.ShareOfLaunches)
                .Take(opt.MaxFunding).Select(w => w.Address)).ToList();
        await LookUpFundingAsync(fundingSet);
        Classify();

        // 6. Full histories of the biggest operator wallets: their transfers reveal links and where profits go.
        var deep = Wallets.Values.Where(w => w.Role is Role.Operator or Role.LikelyOperator)
            .OrderByDescending(w => w.BuySol).Take(opt.Deep).Select(w => w.Address).ToList();
        if (deep.Count > 0)
        {
            Log.Step($"Full histories of {deep.Count} operator wallets");
            foreach (var w in deep)
            {
                var cache = await _fetcher.FetchFullAsync(w, opt.MaxTx, Fmt.Short(w));
                if (cache.Count == 0) continue;
                var h = WalletHistory.Digest(cache, w, findLaunches: true);
                DeepHistories[w] = h;
                _pricePoints.AddRange(h.PricePoints);
                if (h.FirstFunding is not null) Fundings[w] = h.FirstFunding;
            }
            await SetUpPricingAsync();
            BuildMarkets();
        }
        Classify();

        // 7. Funders of the cluster, up to --funding-depth levels.
        await TraceFundingChainsAsync();
        Classify();

        // 8. The launcher's fee wallet: which other wallets use the same tool.
        if (opt.TraceTool && ToolFeeRecipients.Count > 0) await TraceToolAsync(ToolFeeRecipients.First());

        // 9. Exchange / entity names.
        if (opt.Identity) await LoadIdentitiesAsync();
    }

    // ---------------------------------------------------------------- tokens

    async Task FetchTokenWindowsAsync()
    {
        int done = 0;
        var legs = new ConcurrentDictionary<string, List<Leg>>();
        var windows = new ConcurrentDictionary<string, (int, bool)>();
        var points = new ConcurrentBag<PricePoint>();
        var tracked = Analyzed.Select(l => l.Mint).ToHashSet();
        using var gate = new SemaphoreSlim(Math.Max(1, opt.Concurrency));

        await Task.WhenAll(Analyzed.Select(async launch =>
        {
            await gate.WaitAsync();
            try
            {
                var cache = await _fetcher.FetchHeadAsync(launch.Mint, opt.TokenTx);
                var list = new List<Leg>();
                foreach (var raw in cache.Lines)
                {
                    var tx = ParsedTx.Decode(raw);
                    if (tx is null || tx.Failed) continue;
                    list.AddRange(Extract.Legs(tx, m => m == launch.Mint));
                    foreach (var p in Extract.PricePoints(tx, tracked.Contains)) points.Add(p);
                }
                legs[launch.Mint] = list.OrderBy(l => l.Slot).ThenBy(l => l.Index).ToList();
                windows[launch.Mint] = (cache.Count, cache.Meta.HeadExhausted);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                Log.Warn($"Token {Fmt.Short(launch.Mint)}: {ex.Message}");
            }
            finally
            {
                gate.Release();
                Log.Progress("token windows", Interlocked.Increment(ref done), Analyzed.Count);
            }
        }));

        foreach (var (k, v) in legs) _tokenLegs[k] = v;
        foreach (var (k, v) in windows) _tokenWindows[k] = v;
        _pricePoints.AddRange(points);
    }

    async Task SetUpPricingAsync()
    {
        var pricing = new Pricing();
        var tracked = Analyzed.Select(l => l.Mint).ToHashSet();

        // Quote detection: mints that move against launch tokens in many different launches.
        var seenWith = new Dictionary<string, HashSet<string>>();
        void Note(string quote, string launchMint)
        {
            if (tracked.Contains(quote) || quote == Known.Wsol) return;
            if (!seenWith.TryGetValue(quote, out var set)) seenWith[quote] = set = new();
            set.Add(launchMint);
        }
        foreach (var (mint, legs) in _tokenLegs)
            foreach (var leg in legs)
                foreach (var (other, d) in leg.OtherMints)
                    if (Math.Sign(d) == -Math.Sign(leg.TokenDelta)) Note(other, mint);
        foreach (var l in Analyzed)
            foreach (var other in l.OtherLegs.Keys) Note(other, l.Mint);

        int threshold = Math.Max(3, (int)(Analyzed.Count * 0.02));
        foreach (var (mint, launches) in seenWith)
            if (launches.Count >= threshold) pricing.Quotes.Add(mint);

        // Fallback prices from DAS (current price) and user overrides.
        var needed = pricing.Quotes.Where(q => !_assets.ContainsKey(q)).ToList();
        if (needed.Count > 0)
            foreach (var (k, v) in await _metadata.GetAssetsAsync(needed)) _assets[k] = v;
        double? solUsd = _assets.GetValueOrDefault(Known.Wsol)?.PriceUsd ?? opt.SolUsd;
        if (opt.SolUsd is { } forced) solUsd = forced;
        foreach (var q in pricing.Quotes)
        {
            var a = _assets.GetValueOrDefault(q);
            if (a?.Symbol is { Length: > 0 } sym) pricing.Symbols[q] = sym;
            if (Known.StableMints.Contains(q) && solUsd is > 0) pricing.SetFallback(q, 1 / solUsd.Value);
            else if (a?.PriceUsd is > 0 && solUsd is > 0) pricing.SetFallback(q, a.PriceUsd.Value / solUsd.Value);
        }
        foreach (var (mint, px) in opt.QuotePrices) { pricing.Quotes.Add(mint); pricing.SetFallback(mint, px); }

        pricing.AddPoints(_pricePoints.Where(p => pricing.Quotes.Contains(p.Mint)));
        Pricing = pricing;

        foreach (var q in pricing.Quotes.Where(q => !Known.StableMints.Contains(q)))
            Log.Info($"Quote token {pricing.Symbol(q)} ({Fmt.Short(q)}): {pricing.ObservedPoints(q):N0} observed swaps{(pricing.HasFallback(q) ? ", current price as fallback" : "")}.");
    }

    void BuildMarkets()
    {
        var byMint = new Dictionary<string, Launch>();
        var allLaunchMints = AllLaunches.Select(x => x.Mint).ToHashSet();
        foreach (var l in Analyzed)
        {
            var market = new TokenMarket();
            if (_tokenWindows.TryGetValue(l.Mint, out var w)) { market.TxCount = w.TxCount; market.WindowComplete = w.Complete; }
            foreach (var leg in _tokenLegs.GetValueOrDefault(l.Mint) ?? new())
            {
                var v = Pricing.Value(leg, out bool unpriced);
                if (unpriced) market.Unpriced++;
                if (v is Trade t)
                {
                    market.Trades.Add(t);
                    market.LastTrade = t.Time;
                    if (t.SolValue >= 0.01 && t.PriceSol * l.Supply is var mcap && mcap > market.PeakMcapSol) { market.PeakMcapSol = mcap; market.PeakTime = t.Time; }
                    if (t.Quote != "SOL") l.Quote ??= t.Quote;
                }
                else if (v is TokenMove m) market.Moves.Add(m);
                if (leg.OnAmm) market.Migrated = true;
            }
            l.Quote ??= "SOL";
            l.Market = market;

            // Dev buy = SOL out minus network fee, payments, tips and rent, minus quote tokens kept (e.g. leftover PUMP).
            double leftover = l.OtherLegs.Sum(kv => (Pricing.SolPer(kv.Key, l.Time) ?? 0) * kv.Value);
            l.DevBuySol = Math.Max(0, -l.DevSolChange - l.NetworkFeeSol - l.Payments.Sum(p => p.Sol) - l.JitoTipSol - l.RentSol - leftover);
            byMint[l.Mint] = l;
        }

        // The dev's own result per token, from its full history (covers sells after the downloaded window).
        foreach (var l in Analyzed) { l.DevSpentSol = 0; l.DevReceivedSol = 0; l.DevSells = 0; }
        var other = new List<Trade>();
        foreach (var leg in DevHistory.Legs)
        {
            if (Pricing.Quotes.Contains(leg.Mint)) continue;
            if (Pricing.Value(leg, out _) is not Trade t) continue;
            if (byMint.TryGetValue(leg.Mint, out var l))
            {
                if (t.Side == Side.Buy) l.DevSpentSol += -t.NetSol; else { l.DevReceivedSol += t.NetSol; l.DevSells++; }
            }
            else if (!allLaunchMints.Contains(leg.Mint)) other.Add(t);
        }
        DevOtherTrades = other;
    }

    /// <summary>Top-level payments that recur across launches (tool fee wallets), excluding Jito tips.</summary>
    HashSet<string> DetectToolFeeRecipients()
    {
        if (Analyzed.Count == 0) return new();
        return Analyzed.SelectMany(l => l.Payments.Select(p => p.To).Distinct())
            .GroupBy(x => x).Where(g => g.Count() >= Math.Max(3, Analyzed.Count * 0.2))
            .OrderByDescending(g => g.Count()).Select(g => g.Key).ToHashSet();
    }

    // ---------------------------------------------------------------- classification

    void Classify()
    {
        var transfers = DevHistory.Transfers.Concat(DeepHistories.Values.SelectMany(h => h.Transfers)).Where(t => t.IsPlainTransfer).ToList();
        Wallets = Classifier.Run(this, transfers);
        foreach (var (addr, f) in Fundings) if (Wallets.TryGetValue(addr, out var w)) w.Funding = f;
    }

    // ---------------------------------------------------------------- funding

    string FundingCachePath => Path.Combine(_cacheDir, "funding.json");

    async Task LookUpFundingAsync(IEnumerable<string> wallets)
    {
        var cached = File.Exists(FundingCachePath)
            ? JsonSerializer.Deserialize<Dictionary<string, Funding?>>(File.ReadAllText(FundingCachePath)) ?? new()
            : new Dictionary<string, Funding?>();
        if (DevHistory.FirstFunding is { } devFunding) cached[Dev] = devFunding;

        var todo = wallets.Distinct().Where(w => !cached.ContainsKey(w) && !Fundings.ContainsKey(w)).ToList();
        int done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, opt.Concurrency));
        var results = new ConcurrentDictionary<string, Funding?>();
        await Task.WhenAll(todo.Select(async w =>
        {
            await gate.WaitAsync();
            try
            {
                // Online: downloads the wallet's first transactions. Offline: uses whatever is cached.
                var cache = await _fetcher.FetchHeadAsync(w, 20);
                if (cache.Count == 0) return;
                var earliest = cache.Lines.Select(ParsedTx.Decode).OfType<ParsedTx>().OrderBy(t => t.Slot).ThenBy(t => t.Index);
                results[w] = Extract.FirstFunding(earliest, w);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { Log.Warn($"Funding of {Fmt.Short(w)}: {ex.Message}"); }
            finally
            {
                gate.Release();
                if (client is not null) Log.Progress("first funders", Interlocked.Increment(ref done), todo.Count);
            }
        }));
        foreach (var (k, v) in results) cached[k] = v;
        File.WriteAllText(FundingCachePath, JsonSerializer.Serialize(cached, Json.Indented));
        foreach (var w in wallets) if (cached.TryGetValue(w, out var f)) Fundings[w] = f;
    }

    async Task TraceFundingChainsAsync()
    {
        var frontier = Wallets.Values.Where(w => w.IsCluster).Select(w => w.Address).ToHashSet();
        for (int depth = 0; depth < opt.FundingDepth; depth++)
        {
            var funders = frontier.Select(w => Fundings.GetValueOrDefault(w)?.Funder).OfType<string>()
                .Where(f => !Fundings.ContainsKey(f) && !Labels.ContainsKey(f)).Distinct().ToList();
            if (funders.Count == 0) break;
            Log.Step($"Funders of funders (level {depth + 2}): {funders.Count} wallets");
            await LookUpFundingAsync(funders);
            frontier = funders.ToHashSet();
        }
    }

    // ---------------------------------------------------------------- launcher tool

    async Task TraceToolAsync(string feeWallet)
    {
        Log.Step($"Launcher fee wallet {Fmt.Short(feeWallet)}: who else pays it");
        var cache = await _fetcher.FetchFullAsync(feeWallet, opt.ToolMaxTx, "fee wallet");
        if (cache.Count == 0) return;

        var payers = new ConcurrentDictionary<string, (int N, double Sol, int Launches, DateTimeOffset First, DateTimeOffset Last)>();
        var outflows = new ConcurrentBag<Transfer>();
        var fundings = new ConcurrentBag<(long, int, Funding)>();
        Parallel.ForEach(cache.Lines, raw =>
        {
            var tx = ParsedTx.Decode(raw);
            if (tx is null || tx.Failed) return;
            foreach (var signer in tx.Signers.Where(s => s != feeWallet))
            {
                double paid = tx.TopLevelPaymentsFrom(signer).Where(p => p.To == feeWallet).Sum(p => p.Sol);
                if (paid <= 0) continue;
                int launches = tx.InitializedMints.Count(m => m.Mint != Known.Wsol);
                payers.AddOrUpdate(signer, (1, paid, launches, tx.Time, tx.Time),
                    (_, o) => (o.N + 1, o.Sol + paid, o.Launches + launches, tx.Time < o.First ? tx.Time : o.First, tx.Time > o.Last ? tx.Time : o.Last));
            }
            foreach (var t in Extract.Transfers(tx, feeWallet).Where(t => !t.Incoming && t.IsPlainTransfer)) outflows.Add(t);
            if (Extract.FirstFunding(new[] { tx }, feeWallet) is { } f) fundings.Add((tx.Slot, tx.Index, f));
        });

        Tool = new ToolTrace
        {
            FeeWallet = feeWallet,
            TxCount = cache.Count,
            Complete = cache.Meta.Complete,
            Payers = payers.Select(kv => new ToolPayer(kv.Key, kv.Value.N, kv.Value.Sol, kv.Value.Launches, kv.Value.First, kv.Value.Last))
                .OrderByDescending(p => p.Sol).ToList(),
            Outflows = outflows.OrderBy(t => t.Time).ToList(),
            Funding = cache.Meta.Complete ? fundings.OrderBy(f => f.Item1).ThenBy(f => f.Item2).Select(f => f.Item3).FirstOrDefault() : null,
        };
        Log.Info($"{Tool.Payers.Count:N0} wallets paid the fee wallet; {Tool.Payers.Count(p => p.Launches > 0):N0} of them launched tokens with it.");
    }

    // ---------------------------------------------------------------- labels

    void LoadUserLabels()
    {
        var path = opt.LabelsFile ?? Path.Combine(opt.DataDir, "labels.csv");
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split(',', 2);
            if (parts.Length == 2 && parts[0].Trim().Length is >= 32 and <= 44) Labels[parts[0].Trim()] = parts[1].Trim().Trim('"');
        }
        Log.Info($"Loaded {Labels.Count} labels from {path}.");
    }

    async Task LoadIdentitiesAsync()
    {
        var path = Path.Combine(_cacheDir, "identity.json");
        var cached = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(path)) ?? new() : new();

        var wanted = new HashSet<string>();
        foreach (var f in Fundings.Values.OfType<Funding>()) if (f.Funder is not null) wanted.Add(f.Funder);
        foreach (var t in DevHistory.Transfers.Where(t => t.IsPlainTransfer)) wanted.Add(t.Counterparty);
        foreach (var h in DeepHistories.Values) foreach (var t in h.Transfers.Where(t => t.IsPlainTransfer)) wanted.Add(t.Counterparty);
        foreach (var r in ToolFeeRecipients) wanted.Add(r);
        if (Tool is not null) foreach (var t in Tool.Outflows) wanted.Add(t.Counterparty);
        wanted.RemoveWhere(a => a.Length is < 32 or > 44);

        var todo = wanted.Where(a => !cached.ContainsKey(a)).ToList();
        if (client is not null && todo.Count > 0)
        {
            try
            {
                Log.Step($"Identity labels for {todo.Count} addresses");
                for (int i = 0; i < todo.Count; i += 100)
                {
                    var batch = todo.Skip(i).Take(100).ToList();
                    var found = await client.GetIdentitiesAsync(batch);
                    foreach (var a in batch) cached[a] = found.TryGetValue(a, out var id) ? $"{id.Name}|{id.Type}|{id.Category}" : null;
                }
                IdentityAvailable = true;
            }
            catch (FeatureUnavailableException ex)
            {
                Log.Warn($"Exchange/entity labels skipped: {ex.Message.Split(':')[0]}. Add your own with --labels (see README).");
            }
            File.WriteAllText(path, JsonSerializer.Serialize(cached, Json.Indented));
        }
        else IdentityAvailable = cached.Count > 0;

        foreach (var (addr, v) in cached)
            if (v is not null && !Labels.ContainsKey(addr)) Labels[addr] = v.Split('|')[0];
    }

    /// <summary>True when a label marks the address as an exchange (shared funders there are not links).</summary>
    public bool IsExchange(string? address) =>
        address is not null && Labels.TryGetValue(address, out var l) &&
        (l.Contains("exchange", StringComparison.OrdinalIgnoreCase) || new[] { "Binance", "Bybit", "Coinbase", "Kraken", "OKX", "KuCoin", "Gate", "MEXC", "Bitget", "HTX", "Crypto.com" }.Any(x => l.Contains(x, StringComparison.OrdinalIgnoreCase)));

    public string Name(string address) => address == Dev ? "DEV" : Labels.TryGetValue(address, out var l) ? $"{l} ({Fmt.Short(address)})" : Fmt.Short(address);

    void PrintEstimate()
    {
        if (client is null) return;
        int tokens = Analyzed.Count(l => !TxCache.Exists(Path.Combine(_cacheDir, "tx"), l.Mint));
        long credits = tokens * (long)Math.Max(10, (int)Math.Ceiling(opt.TokenTx / 100.0) * 10) + opt.MaxFunding * 10L + 2_000;
        Log.Info($"Analysing {Analyzed.Count:N0} launches ({tokens:N0} not cached yet). Estimated cost: ~{credits:N0} Helius credits on top of the {client.Credits:N0} used so far (more with fallback RPC or --deep).");
    }

    /// <summary>Plain SOL/USD transfers from all downloaded wallet histories, each counted once.</summary>
    public List<Flow> Flows() =>
        DevHistory.Transfers.Concat(DeepHistories.Values.SelectMany(h => h.Transfers))
            .Where(t => t.IsPlainTransfer)
            .Select(t => t.Incoming ? new Flow(t.Counterparty, t.Wallet, t.Amount, t.Asset, t.Time, t.Signature) : new Flow(t.Wallet, t.Counterparty, t.Amount, t.Asset, t.Time, t.Signature))
            .DistinctBy(f => (f.Signature, f.From, f.To, f.Asset, Math.Round(f.Amount, 9)))
            .ToList();
}
