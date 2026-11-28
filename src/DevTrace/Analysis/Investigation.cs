using DevTrace.Collect;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Analysis;

/// <summary>
/// Runs the investigation of one dev wallet in stages (download or read cache → value → classify → widen → classify)
/// and keeps every result the report and the CSV export need.
/// </summary>
sealed class Investigation
{
    readonly Options _opt;
    readonly HeliusClient? _client;
    readonly string _cacheDir;
    readonly HistoryFetcher _fetcher;
    readonly Metadata _metadata;
    readonly Dictionary<string, AssetInfo> _assets = new();

    public Investigation(Options opt, HeliusClient? client)
    {
        _opt = opt;
        _client = client;
        _cacheDir = Path.Combine(opt.DataDir, "cache");
        _fetcher = new HistoryFetcher(client, Path.Combine(_cacheDir, "tx"), opt.Concurrency);
        _metadata = new Metadata(client, _cacheDir, opt.OffChain && client is not null, 8);
        Labels = new LabelBook(opt.Identity ? client : null, _cacheDir);
        Funding = new FundingTracer(_fetcher, _cacheDir, opt.Concurrency);
        Windows = new TokenWindows(_fetcher, opt.Concurrency);
    }

    public string Dev => _opt.Dev;
    public Options Options => _opt;
    public HeliusClient? Client => _client;

    public WalletHistory DevHistory { get; private set; } = null!;
    public List<Launch> AllLaunches { get; private set; } = new();
    /// <summary>Launches whose trading window was analysed (all, or the --max-tokens most recent).</summary>
    public List<Launch> Analyzed { get; private set; } = new();
    public TokenWindows Windows { get; }
    public Pricing Pricing { get; private set; } = new();
    public Dictionary<string, WalletProfile> Wallets { get; private set; } = new();
    public FundingTracer Funding { get; }
    public Dictionary<string, FundingSource> Sources { get; private set; } = new();
    public Dictionary<string, WalletHistory> DeepHistories { get; } = new();
    public LabelBook Labels { get; }
    public CommonControl CoSigns { get; private set; } = CommonControl.Build(Array.Empty<CoSignObs>());
    public List<LaunchPaymentRecipient> PaymentRecipients { get; private set; } = new();
    public HashSet<string> ToolFeeRecipients { get; private set; } = new();
    public ToolTrace? Tool { get; private set; }
    public List<Trade> DevOtherTrades { get; private set; } = new();
    public Dictionary<string, Balance> Balances { get; private set; } = new();
    public EconomicsResult Economics { get; private set; } = null!;

    public IEnumerable<WalletHistory> Histories => DeepHistories.Values.Prepend(DevHistory);

    public async Task RunAsync()
    {
        Labels.LoadFile(_opt.LabelsFile ?? Path.Combine(_opt.DataDir, "labels.csv"), required: _opt.LabelsFile is not null);

        // 1. The dev wallet: launches, own trades, transfers, first funding.
        Log.Step($"Dev wallet history {Dev}");
        var devCache = await _fetcher.FetchFullAsync(Dev, _opt.MaxTx, "dev");
        if (devCache.Count == 0) throw new InvalidOperationException(_client is null ? "Nothing cached for this wallet. Run with 'run' first." : "The wallet has no transactions.");
        DevHistory = WalletHistory.Digest(devCache, Dev, findLaunches: true);
        Funding.Seed(Dev, DevHistory.FirstFunding);
        AllLaunches = DevHistory.Launches;
        Log.Info($"{DevHistory.TxCount:N0} transactions, {AllLaunches.Count:N0} tokens created, {DevHistory.Transfers.Count(t => t.IsPlainTransfer):N0} SOL/USD transfers.");
        if (AllLaunches.Count == 0) Log.Warn("No token creations found in this wallet's history. The report covers its trades and links only.");
        Analyzed = _opt.MaxTokens > 0 ? AllLaunches.TakeLast(_opt.MaxTokens).ToList() : AllLaunches.ToList();

        PaymentRecipients = DevLedger.ClassifyRecipients(AllLaunches, DevHistory.Transfers);
        ToolFeeRecipients = PaymentRecipients.Where(r => r.Kind == PaymentKind.LauncherFee).Select(r => r.Address).ToHashSet();
        foreach (var r in PaymentRecipients.Where(r => r.Kind == PaymentKind.BuyRouting))
            Log.Info($"Dev-buy routing wallet {Fmt.Short(r.Address)}: {r.InCreateTx + r.NearLaunch:N0} payments at launches, median {r.MedianSol:0.###} SOL.");
        PrintEstimate();

        // 2. Token metadata (DAS + off-chain JSON with socials).
        Log.Step("Token metadata");
        await LoadAssetsAsync(Analyzed.Select(l => l.Mint).Append(Known.Wsol).Append(Known.Usdc));
        await _metadata.FillAsync(Analyzed, _assets);

        // 3. Early trading window of every token.
        Log.Step($"Trading windows of {Analyzed.Count:N0} tokens (first {_opt.TokenTx} transactions each)");
        await Windows.FetchAsync(Analyzed, _opt.TokenTx);

        // 4. Value every trade, then a first classification.
        await ValueAsync();
        Classify();

        // 5. First funders of the dev and likely cluster members, with relays resolved.
        Log.Step("Funding sources");
        var candidates = Wallets.Values.Where(w => w.Role != Role.Dev && (w.Score >= 2 || w.ShareOfLaunches >= 0.05 || w.CoSignedLaunches > 0))
            .OrderByDescending(w => w.Score).ThenByDescending(w => w.ShareOfLaunches)
            .Take(_opt.MaxFunding).Select(w => w.Address).Prepend(Dev).ToList();
        await Funding.LookUpAsync(candidates);
        await ResolveSourcesAsync();
        Classify();

        // 6. Full histories of the biggest linked wallets: their transfers reveal more links and where the money goes.
        var deep = Wallets.Values.Where(w => w.IsCluster && w.Role != Role.Dev)
            .OrderByDescending(w => w.IsConfirmedCluster).ThenByDescending(w => w.BuySol)
            .Take(_opt.Deep).Select(w => w.Address).ToList();
        if (deep.Count > 0)
        {
            Log.Step($"Full histories of {deep.Count} cluster wallets");
            foreach (var w in deep)
            {
                var cache = await _fetcher.FetchFullAsync(w, _opt.MaxTx, Fmt.Short(w));
                if (cache.Count == 0) continue;
                var h = WalletHistory.Digest(cache, w, findLaunches: true);
                DeepHistories[w] = h;
                Funding.Seed(w, h.FirstFunding);
            }
            await ValueAsync();
            Classify();
        }

        // 7. Funders of the cluster, up to --funding-depth levels; then names for the addresses found.
        await Funding.TraceChainsAsync(Wallets.Values.Where(w => w.IsCluster).Select(w => w.Address), _opt.FundingDepth, Labels.IsExchange);
        if (_opt.Identity) await Labels.ResolveAsync(AddressesToName());
        await ResolveSourcesAsync();
        Classify();

        // 8. The launcher's fee wallet: who else uses the tool, and whether its fees come back to the dev.
        if (_opt.TraceTool && TopFeeWallet() is { } feeWallet)
        {
            Tool = await ToolTracer.TraceAsync(_fetcher, feeWallet, _opt.ToolMaxTx);
            if (Tool is not null)
            {
                Tool.ReturnsToDev = ToolTracer.ReturnsToDev(Tool, Dev, Histories.SelectMany(h => h.Transfers).Where(t => t.Wallet == Dev), Labels.IsExchange);
                Classify();
            }
        }

        LogQuotes();

        // 9. Economics, reconciled against the dev's current balance.
        Balances = await new Balances(_client, _cacheDir).GetAsync(new[] { Dev });
        Economics = Analysis.Economics.Compute(this);
    }

    async Task ValueAsync()
    {
        var quotes = MarketBuilder.DetectQuotes(Analyzed, Windows);
        await LoadAssetsAsync(quotes.Where(q => !_assets.ContainsKey(q)));
        var points = Windows.PricePoints.Concat(Histories.SelectMany(h => h.PricePoints));
        Pricing = MarketBuilder.CreatePricing(quotes.Concat(Known.StableMints), _assets, points, _opt);

        foreach (var l in Analyzed) l.Market = MarketBuilder.Build(l, Windows.Get(l.Mint), Pricing);
        DevOtherTrades = DevLedger.Apply(AllLaunches, DevHistory, Pricing, PaymentRecipients);
        CoSigns = CommonControl.Build(Windows.ByMint.Values.SelectMany(w => w.CoSigned).Concat(Histories.SelectMany(h => h.CoSigned)));

    }

    void LogQuotes()
    {
        foreach (var q in Pricing.Quotes.Where(q => !Known.StableMints.Contains(q)))
            Log.Info($"Quote token {Pricing.Symbol(q)} ({Fmt.Short(q)}): {Pricing.ObservedPoints(q):N0} observed swaps{(Pricing.HasFallback(q) ? ", current price as fallback" : "")}.");
    }

    void Classify()
    {
        var transfers = Histories.SelectMany(h => h.Transfers).Where(t => t.IsPlainTransfer).ToList();
        Wallets = Classifier.Run(new ClassifierInput(Dev, Analyzed, transfers, Funding.Fundings, Sources, CoSigns,
            ToolFeeRecipients, Tool?.IsPrivate, Labels, PlainName));
    }

    async Task ResolveSourcesAsync()
    {
        var wallets = Funding.Fundings.Keys.Where(w => w == Dev || Wallets.ContainsKey(w)).ToList();
        Sources = await Funding.ResolveSourcesAsync(wallets, Labels.IsExchange);
        int relayed = Sources.Values.Count(s => s.ViaRelay);
        if (relayed > 0) Log.Info($"{relayed} wallets were funded through one-time relay wallets; their real source is used.");
    }

    async Task LoadAssetsAsync(IEnumerable<string> mints)
    {
        foreach (var (k, v) in await _metadata.GetAssetsAsync(mints)) _assets[k] = v;
    }

    string? TopFeeWallet() => PaymentRecipients.Where(r => r.Kind == PaymentKind.LauncherFee).MaxBy(r => r.InCreateTx)?.Address;

    IEnumerable<string> AddressesToName()
    {
        var wanted = new HashSet<string>();
        foreach (var f in Funding.Fundings.Values.OfType<Funding>()) if (f.Funder is not null) wanted.Add(f.Funder);
        foreach (var s in Sources.Values) { if (s.Source is not null) wanted.Add(s.Source); wanted.UnionWith(s.Relays); }
        foreach (var h in Histories) foreach (var t in h.Transfers.Where(t => t.IsPlainTransfer)) wanted.Add(t.Counterparty);
        foreach (var r in PaymentRecipients) wanted.Add(r.Address);
        return wanted;
    }

    /// <summary>Name for evidence texts (no markdown).</summary>
    public string PlainName(string address) => address == Dev ? "DEV" : Labels.Get(address) is { } l ? $"{l} ({Fmt.Short(address)})" : Fmt.Short(address);

    public WalletProfile? Wallet(string address) => Wallets.GetValueOrDefault(address);

    /// <summary>Plain SOL/USD transfers from all downloaded wallet histories, each counted once.</summary>
    public List<Flow> Flows() =>
        Histories.SelectMany(h => h.Transfers)
            .Where(t => t.IsPlainTransfer)
            .Select(t => t.Incoming ? new Flow(t.Counterparty, t.Wallet, t.Amount, t.Asset, t.Time, t.Signature) : new Flow(t.Wallet, t.Counterparty, t.Amount, t.Asset, t.Time, t.Signature))
            .DistinctBy(f => (f.Signature, f.From, f.To, f.Asset, Math.Round(f.Amount, 9)))
            .ToList();

    void PrintEstimate()
    {
        if (_client is null) return;
        int tokens = Analyzed.Count(l => !TxCache.Exists(Path.Combine(_cacheDir, "tx"), l.Mint));
        long perToken = Math.Max(10, (int)Math.Ceiling(_opt.TokenTx / 100.0) * 10);
        long funding = File.Exists(Path.Combine(_cacheDir, "funding.json")) ? 0 : _opt.MaxFunding * 10L;
        long credits = tokens * perToken + funding;
        Log.Info($"Analysing {Analyzed.Count:N0} launches ({tokens:N0} not cached yet). Estimated cost of token windows and funders: ~{credits:N0} Helius credits " +
                 $"on top of the {_client.Credits:N0} used so far; uncached --deep and fee-wallet histories add ~10 credits per 100 transactions (10× more with the fallback RPC).");
    }
}
