using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevTrace.Util;

namespace DevTrace.Helius;

/// <summary>The plan or endpoint does not support a method; callers switch to a fallback.</summary>
sealed class FeatureUnavailableException(string message) : Exception(message);

/// <summary>One page of getTransactionsForAddress (raw jsonParsed transactions) plus the cursor for the next page.</summary>
sealed record HistoryPage(List<string> Transactions, string? NextToken);

sealed record SignatureInfo(string Signature, long Slot, long BlockTime, bool Failed);

/// <summary>
/// Helius client. Uses standard Solana RPC (jsonParsed raw transactions), the Helius-only getTransactionsForAddress
/// history method, DAS for token metadata and the Wallet API for exchange identities. Thread-safe; all calls share one rate limiter.
/// </summary>
sealed class HeliusClient : IDisposable
{
    const int MaxRetries = 7;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(90) };
    readonly string _rpcUrl;
    readonly string _apiBase;
    readonly string _key;
    readonly RateLimiter _limiter;
    long _calls, _credits;

    public long Calls => Interlocked.Read(ref _calls);
    public long Credits => Interlocked.Read(ref _credits);

    public HeliusClient(string apiKey, double requestsPerSecond)
    {
        _key = apiKey;
        _rpcUrl = RpcUrl(Environment.GetEnvironmentVariable("HELIUS_RPC_URL"), apiKey);
        _apiBase = (Environment.GetEnvironmentVariable("HELIUS_API_URL") ?? "https://api.helius.xyz").TrimEnd('/');
        _limiter = new RateLimiter(requestsPerSecond);
    }

    /// <summary>RPC endpoint with the key attached; a custom URL that already carries an api-key is used as is.</summary>
    internal static string RpcUrl(string? custom, string apiKey)
    {
        var url = string.IsNullOrWhiteSpace(custom) ? "https://mainnet.helius-rpc.com/" : custom.Trim();
        if (url.Contains("api-key=", StringComparison.OrdinalIgnoreCase)) return url;
        if (!url.Contains('?')) url = url.TrimEnd('/') + "/";
        return url + (url.Contains('?') ? "&" : "?") + "api-key=" + Uri.EscapeDataString(apiKey);
    }

    // ---------------------------------------------------------------- history

    /// <summary>
    /// Helius getTransactionsForAddress, full jsonParsed transactions. Billed 10 credits per 100 returned.
    /// Throws <see cref="FeatureUnavailableException"/> when the method is not available on the key's plan.
    /// </summary>
    public async Task<HistoryPage> GetTransactionsForAddressAsync(string address, bool ascending, int limit, string? paginationToken,
        long? slotGreaterThan = null, bool succeededOnly = true)
    {
        var options = new JsonObject
        {
            ["transactionDetails"] = "full",
            ["sortOrder"] = ascending ? "asc" : "desc",
            ["limit"] = limit,
            ["encoding"] = "jsonParsed",
            // Per Helius docs, 1 returns legacy, v0 and v1 transactions.
            ["maxSupportedTransactionVersion"] = int.TryParse(Environment.GetEnvironmentVariable("HELIUS_MAX_TX_VERSION"), out var v) ? v : 1,
            ["commitment"] = "confirmed",
        };
        if (paginationToken is not null) options["paginationToken"] = paginationToken;
        var filters = new JsonObject();
        if (succeededOnly) filters["status"] = "succeeded";
        if (slotGreaterThan is { } gt) filters["slot"] = new JsonObject { ["gt"] = gt };
        if (filters.Count > 0) options["filters"] = filters;

        using var doc = await RpcAsync("getTransactionsForAddress", new JsonArray(address, options), creditsFor: null);
        var result = doc.RootElement.GetProperty("result");
        var txs = result.Arr("data").Select(e => e.GetRawText()).ToList();
        AddCredits(Math.Max(10, (int)Math.Ceiling(txs.Count / 100.0) * 10));
        return new HistoryPage(txs, result.Str("paginationToken"));
    }

    /// <summary>Standard getSignaturesForAddress, newest first, up to 1,000 per page.</summary>
    public async Task<List<SignatureInfo>> GetSignaturesAsync(string address, string? before)
    {
        var options = new JsonObject { ["limit"] = 1000, ["commitment"] = "confirmed" };
        if (before is not null) options["before"] = before;
        using var doc = await RpcAsync("getSignaturesForAddress", new JsonArray(address, options), creditsFor: 1);
        return doc.RootElement.GetProperty("result").EnumerateArray().Select(e => new SignatureInfo(
            e.Str("signature")!, e.Long("slot"), e.Long("blockTime"), e.Has("err"))).ToList();
    }

    /// <summary>Standard getTransaction in jsonParsed encoding; null if the node does not return it.</summary>
    public async Task<string?> GetTransactionAsync(string signature)
    {
        var options = new JsonObject { ["encoding"] = "jsonParsed", ["maxSupportedTransactionVersion"] = 0, ["commitment"] = "confirmed" };
        using var doc = await RpcAsync("getTransaction", new JsonArray(signature, options), creditsFor: 1);
        return doc.RootElement.Get("result") is { ValueKind: JsonValueKind.Object } r ? r.GetRawText() : null;
    }

    public async Task<double> GetBalanceSolAsync(string address)
    {
        using var doc = await RpcAsync("getBalance", new JsonArray(address), creditsFor: 1);
        return doc.RootElement.GetProperty("result").Long("value") / 1e9;
    }

    // ---------------------------------------------------------------- DAS

    /// <summary>DAS getAssetBatch (max 1,000 ids per call, 10 credits).</summary>
    public async Task<List<string>> GetAssetBatchAsync(IReadOnlyList<string> ids)
    {
        var p = new JsonObject { ["ids"] = new JsonArray(ids.Select(i => (JsonNode)i!).ToArray()) };
        using var doc = await RpcAsync("getAssetBatch", p, creditsFor: 10);
        return doc.RootElement.GetProperty("result").EnumerateArray()
            .Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.GetRawText()).ToList();
    }

    // ---------------------------------------------------------------- Wallet API

    /// <summary>
    /// Wallet API batch identity (exchanges, protocols, known entities), up to 100 addresses.
    /// Paid plans only: throws <see cref="FeatureUnavailableException"/> on 401/403.
    /// </summary>
    public async Task<Dictionary<string, (string Name, string Type, string Category)>> GetIdentitiesAsync(IReadOnlyList<string> addresses)
    {
        var body = JsonSerializer.Serialize(new { addresses });
        var text = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_apiBase}/v1/wallet/batch-identity?api-key={Uri.EscapeDataString(_key)}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }, credits: 100, featureName: "Wallet Identity API");
        using var doc = JsonDocument.Parse(text);
        var map = new Dictionary<string, (string, string, string)>();
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray() : doc.RootElement.Arr("data");
        foreach (var e in items)
        {
            var addr = e.Str("address");
            var name = e.Str("name");
            if (addr is null || string.IsNullOrWhiteSpace(name)) continue;
            map[addr] = (name, e.Str("type") ?? "", e.Str("category") ?? "");
        }
        return map;
    }

    // ---------------------------------------------------------------- transport

    async Task<JsonDocument> RpcAsync(string method, JsonNode parameters, int? creditsFor)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
        var text = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, _rpcUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }, creditsFor ?? 0, method);

        var doc = JsonDocument.Parse(text);
        if (doc.RootElement.Get("error") is { } err)
        {
            long code = err.Long("code");
            string msg = err.Str("message") ?? err.GetRawText();
            doc.Dispose();
            bool unavailable = code is -32601 or -32600 or 403
                || msg.Contains("not available", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("upgrade", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("plan", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("method not found", StringComparison.OrdinalIgnoreCase);
            if (unavailable) throw new FeatureUnavailableException($"{method}: {msg}");
            throw new InvalidOperationException($"RPC {method} failed ({code}): {Trim(msg)}");
        }
        return doc;
    }

    async Task<string> SendAsync(Func<HttpRequestMessage> make, int credits, string featureName)
    {
        for (int attempt = 0; ; attempt++)
        {
            TimeSpan? delay = null;
            await _limiter.WaitAsync();
            Interlocked.Increment(ref _calls);
            try
            {
                using var req = make();
                using var res = await _http.SendAsync(req);
                var text = await res.Content.ReadAsStringAsync();
                if (res.IsSuccessStatusCode)
                {
                    AddCredits(credits);
                    return text;
                }
                if (res.StatusCode is HttpStatusCode.Unauthorized)
                    throw new InvalidOperationException($"Helius rejected the API key (401): {Trim(text)}");
                if (res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.PaymentRequired)
                    throw new FeatureUnavailableException($"{featureName} is not available for this API key ({(int)res.StatusCode}): {Trim(text)}");
                if (res.StatusCode == HttpStatusCode.NotFound && featureName == "Wallet Identity API")
                    return "[]";

                bool retryable = res.StatusCode == HttpStatusCode.TooManyRequests || (int)res.StatusCode >= 500;
                if (!retryable || attempt >= MaxRetries)
                    throw new InvalidOperationException($"Helius HTTP {(int)res.StatusCode} on {featureName}: {Trim(text)}");
                if (res.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    _limiter.Backoff();
                    // Honour the server's Retry-After when it sends one.
                    if (res.Headers.RetryAfter?.Delta is { } wait && wait > TimeSpan.Zero) delay = wait < TimeSpan.FromSeconds(60) ? wait : TimeSpan.FromSeconds(60);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < MaxRetries)
            {
                Log.Warn($"Network error on {featureName} ({ex.GetType().Name}), retrying...");
            }
            await Task.Delay(delay ?? TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt))));
        }
    }

    void AddCredits(int n) => Interlocked.Add(ref _credits, n);
    static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
    public void Dispose() => _http.Dispose();

    /// <summary>Spaces calls evenly at the configured rate; slows down after HTTP 429.</summary>
    sealed class RateLimiter(double perSecond)
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        TimeSpan _interval = TimeSpan.FromSeconds(1.0 / Math.Max(0.1, perSecond));
        DateTime _next = DateTime.UtcNow;

        public async Task WaitAsync()
        {
            await _gate.WaitAsync();
            try
            {
                var now = DateTime.UtcNow;
                if (_next > now) await Task.Delay(_next - now);
                _next = (_next > now ? _next : now) + _interval;
            }
            finally { _gate.Release(); }
        }

        public void Backoff() => _interval = TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(2).Ticks, (long)(_interval.Ticks * 1.5)));
    }
}
