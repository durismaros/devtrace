using System.Text.Json;
using System.Text.RegularExpressions;
using DevTrace.Helius;
using DevTrace.Util;

namespace DevTrace.Analysis;

sealed record AssetInfo(string Id, string? Name, string? Symbol, string? Uri, string? Description, string? Image, string? ExternalUrl,
    double? Supply, int? Decimals, double? PriceUsd);

/// <summary>Token metadata: DAS (on-chain name/symbol/uri, supply, price) plus the off-chain JSON the uri points to (socials, description, image).</summary>
sealed partial class Metadata(HeliusClient? client, string cacheDir, bool fetchOffChain, int concurrency)
{
    readonly string _assetsPath = Path.Combine(cacheDir, "assets.jsonl");
    readonly string _metaDir = Path.Combine(cacheDir, "metadata");

    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (DevTrace)");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    // ---------------------------------------------------------------- DAS

    public async Task<Dictionary<string, AssetInfo>> GetAssetsAsync(IEnumerable<string> ids)
    {
        Directory.CreateDirectory(cacheDir);
        var cached = new Dictionary<string, string>();
        if (File.Exists(_assetsPath))
            foreach (var line in File.ReadLines(_assetsPath))
            {
                try
                {
                    using var d = JsonDocument.Parse(line);
                    if (d.RootElement.Str("id") is { } id) cached[id] = line;
                }
                catch (JsonException) { }
            }

        var wanted = ids.Distinct().ToList();
        var missing = wanted.Where(id => !cached.ContainsKey(id)).ToList();
        if (client is not null && missing.Count > 0)
        {
            for (int i = 0; i < missing.Count; i += 1000)
            {
                var batch = missing.Skip(i).Take(1000).ToList();
                var lines = await client.GetAssetBatchAsync(batch);
                File.AppendAllLines(_assetsPath, lines);
                foreach (var l in lines)
                {
                    using var d = JsonDocument.Parse(l);
                    if (d.RootElement.Str("id") is { } id) cached[id] = l;
                }
                Log.Progress("token metadata (DAS)", Math.Min(i + 1000, missing.Count), missing.Count);
            }
        }

        var result = new Dictionary<string, AssetInfo>();
        foreach (var id in wanted)
            if (cached.TryGetValue(id, out var line)) result[id] = ParseAsset(line);
        return result;
    }

    static AssetInfo ParseAsset(string json)
    {
        using var d = JsonDocument.Parse(json);
        var e = d.RootElement;
        var ti = e.Get("token_info");
        int? decimals = ti?.Get("decimals") is { } dec ? (int)dec.GetInt64() : null;
        double? supply = ti?.Dbl("supply") is { } s && decimals is { } dd ? s / Math.Pow(10, dd) : null;
        return new AssetInfo(
            e.Str("id")!,
            e.PathStr("content.metadata.name"), e.PathStr("content.metadata.symbol"), e.PathStr("content.json_uri"),
            e.PathStr("content.metadata.description"), e.PathStr("content.links.image"), e.PathStr("content.links.external_url"),
            supply, decimals, ti?.Path("price_info")?.Dbl("price_per_token"));
    }

    // ---------------------------------------------------------------- off-chain JSON

    public async Task FillAsync(IReadOnlyList<Launch> launches, IReadOnlyDictionary<string, AssetInfo> assets)
    {
        Directory.CreateDirectory(_metaDir);
        foreach (var l in launches)
        {
            assets.TryGetValue(l.Mint, out var a);
            l.Name ??= a?.Name;
            l.Symbol ??= a?.Symbol;
            l.Uri ??= a?.Uri;
            if (a?.Supply is > 0) l.Supply = a.Supply.Value;
            l.Meta = new TokenMeta { Name = l.Name, Symbol = l.Symbol, Uri = l.Uri, Description = a?.Description, Image = a?.Image, Website = a?.ExternalUrl };
        }

        var todo = launches.Where(l => !string.IsNullOrWhiteSpace(l.Uri)).ToList();
        int done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        await Task.WhenAll(todo.Select(async l =>
        {
            await gate.WaitAsync();
            try
            {
                var body = await LoadOffChainAsync(l.Mint, l.Uri!);
                Apply(l.Meta!, body);
            }
            finally
            {
                gate.Release();
                Log.Progress("off-chain metadata", Interlocked.Increment(ref done), todo.Count);
            }
        }));

        foreach (var l in launches)
            l.Meta!.X = ParseX(l.Meta.Twitter) ?? ParseX(FindUrl(l.Meta.Description, XUrl()));
    }

    /// <summary>Returns the cached or freshly downloaded JSON body, or an error marker.</summary>
    async Task<(string? Body, string? Error)> LoadOffChainAsync(string mint, string uri)
    {
        var path = Path.Combine(_metaDir, mint + ".json");
        if (File.Exists(path))
        {
            using var d = JsonDocument.Parse(File.ReadAllText(path));
            var body = d.RootElement.Get("body");
            if (body is not null) return (body.Value.GetRawText(), null);
            if (!fetchOffChain) return (null, d.RootElement.Str("error"));
        }
        if (!fetchOffChain) return (null, "not downloaded (--no-offchain)");

        string? lastError = null;
        foreach (var url in Candidates(uri))
        {
            try
            {
                using var res = await Http.GetAsync(url);
                if (!res.IsSuccessStatusCode) { lastError = $"HTTP {(int)res.StatusCode}"; continue; }
                var text = await res.Content.ReadAsStringAsync();
                if (text.Length > 300_000) { lastError = "body too large"; continue; }
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { lastError = "not a JSON object"; continue; }
                var raw = doc.RootElement.GetRawText();
                File.WriteAllText(path, $"{{\"uri\":{JsonSerializer.Serialize(uri)},\"body\":{raw}}}");
                return (raw, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                lastError = ex.GetType().Name;
            }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new { uri, error = lastError }));
        return (null, lastError);
    }

    static IEnumerable<string> Candidates(string uri)
    {
        var m = IpfsPath().Match(uri);
        if (!m.Success)
        {
            if (uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) yield return uri;
            else if (uri.StartsWith("ar://")) yield return "https://arweave.net/" + uri[5..];
            yield break;
        }
        string rest = m.Groups["rest"].Value;
        if (uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) yield return uri;
        foreach (var g in new[] { "https://ipfs.io/ipfs/", "https://dweb.link/ipfs/", "https://gateway.pinata.cloud/ipfs/" })
            if (!uri.StartsWith(g)) yield return g + rest;
    }

    static void Apply(TokenMeta meta, (string? Body, string? Error) loaded)
    {
        if (loaded.Body is null) { meta.OffChainError = loaded.Error; return; }
        using var d = JsonDocument.Parse(loaded.Body);
        var e = d.RootElement;
        var ext = e.Get("extensions") ?? default;
        string? Pick(string key) => NonEmpty(e.Str(key)) ?? (ext.ValueKind == JsonValueKind.Object ? NonEmpty(ext.Str(key)) : null);

        meta.OffChainLoaded = true;
        meta.Name ??= Pick("name");
        meta.Symbol ??= Pick("symbol");
        meta.Description = Pick("description") ?? meta.Description;
        meta.Image = Pick("image") ?? meta.Image;
        meta.Twitter = Pick("twitter") ?? Pick("x");
        meta.Telegram = Pick("telegram");
        meta.Website = Pick("website") ?? meta.Website;
        meta.CreatedOn = Pick("createdOn") ?? Pick("created_on");
    }

    static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static string? FindUrl(string? text, Regex pattern) => text is null ? null : pattern.Match(text) is { Success: true } m ? m.Value : null;

    static readonly HashSet<string> ReservedHandles = new(StringComparer.OrdinalIgnoreCase) { "i", "home", "search", "intent", "hashtag", "share", "explore", "messages", "settings" };

    /// <summary>Parses an X/Twitter link or bare handle into kind (status, profile, community, search, other) + handle + status id.</summary>
    public static XLink? ParseX(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (BareHandle().Match(s) is { Success: true } bh) return new XLink("profile", bh.Groups[1].Value, null);
        var m = XParts().Match(s);
        if (!m.Success) return new XLink("other", null, null);
        string path = m.Groups["path"].Value;
        if (Community().Match(path) is { Success: true }) return new XLink("community", null, null);
        if (Status().Match(path) is { Success: true } st)
        {
            string? handle = st.Groups["user"].Value is var u && u.Length > 0 && !ReservedHandles.Contains(u) ? u : null;
            return new XLink("status", handle, long.TryParse(st.Groups["id"].Value, out var id) ? id : null);
        }
        if (path.StartsWith("search", StringComparison.OrdinalIgnoreCase) || path.StartsWith("hashtag", StringComparison.OrdinalIgnoreCase)) return new XLink("search", null, null);
        if (Profile().Match(path) is { Success: true } pr && !ReservedHandles.Contains(pr.Groups[1].Value)) return new XLink("profile", pr.Groups[1].Value, null);
        return new XLink("other", null, null);
    }

    [GeneratedRegex(@"(?:/ipfs/|ipfs://)(?<rest>.+)$")] private static partial Regex IpfsPath();
    [GeneratedRegex(@"https?://(?:www\.|mobile\.)?(?:twitter|x)\.com/\S+", RegexOptions.IgnoreCase)] private static partial Regex XUrl();
    [GeneratedRegex(@"^@?([A-Za-z0-9_]{1,15})$")] private static partial Regex BareHandle();
    [GeneratedRegex(@"^(?:https?://)?(?:www\.|mobile\.)?(?:twitter|x)\.com/(?<path>[^?#]*)", RegexOptions.IgnoreCase)] private static partial Regex XParts();
    [GeneratedRegex(@"^i/communities/\d+", RegexOptions.IgnoreCase)] private static partial Regex Community();
    [GeneratedRegex(@"^(?:(?<user>[A-Za-z0-9_]{1,15})|i(?:/web)?)/status(?:es)?/(?<id>\d+)", RegexOptions.IgnoreCase)] private static partial Regex Status();
    [GeneratedRegex(@"^([A-Za-z0-9_]{1,15})/?$")] private static partial Regex Profile();
}
