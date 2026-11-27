using System.Text.Json;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Collect;

/// <summary>
/// Names for addresses, by priority: the user's labels file, then built-in labels (<see cref="Known.Labels"/>),
/// then the Helius Wallet Identity API (paid plans, cached).
/// </summary>
sealed class LabelBook(HeliusClient? client, string cacheDir)
{
    readonly Dictionary<string, string> _labels = new(Known.Labels);
    readonly string _identityPath = Path.Combine(cacheDir, "identity.json");

    public bool IdentityAvailable { get; private set; }
    public IReadOnlyDictionary<string, string> All => _labels;

    public string? Get(string? address) => address is not null && _labels.TryGetValue(address, out var l) ? l : null;
    public bool Has(string address) => _labels.ContainsKey(address);

    /// <summary>True when the address is labelled as an exchange: wallets sharing it as funder are not linked.</summary>
    public bool IsExchange(string? address) => Get(address) is { } l && Known.LooksLikeExchange(l);

    public bool IsRewards(string? address) => Get(address) is { } l && Known.LooksLikeRewards(l);

    public void LoadFile(string path)
    {
        if (!File.Exists(path)) return;
        int n = 0;
        foreach (var line in File.ReadLines(path))
        {
            var parts = line.Split(',', 2);
            if (parts.Length != 2 || parts[0].Trim().Length is < 32 or > 44) continue;
            _labels[parts[0].Trim()] = parts[1].Trim().Trim('"');
            n++;
        }
        Log.Info($"Loaded {n} labels from {path}.");
    }

    /// <summary>Asks the Wallet Identity API about addresses not labelled yet. Answers (including "unknown") are cached.</summary>
    public async Task ResolveAsync(IEnumerable<string> addresses)
    {
        var cached = File.Exists(_identityPath)
            ? JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(_identityPath)) ?? new()
            : new Dictionary<string, string?>();
        IdentityAvailable = cached.Values.Any(v => v is not null);

        var todo = addresses.Where(a => a.Length is >= 32 and <= 44 && !_labels.ContainsKey(a) && !cached.ContainsKey(a)).Distinct().ToList();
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
                File.WriteAllText(_identityPath, JsonSerializer.Serialize(cached, Json.Indented));
            }
            catch (FeatureUnavailableException ex)
            {
                Log.Warn($"Exchange/entity labels skipped: {ex.Message.Split(':')[0]}. Add your own to data/labels.csv (see README).");
            }
        }

        foreach (var (address, value) in cached)
        {
            if (value is null || _labels.ContainsKey(address)) continue;
            var parts = value.Split('|');
            bool exchange = parts.Length > 2 && (parts[1] + parts[2]).Contains("exchange", StringComparison.OrdinalIgnoreCase);
            _labels[address] = exchange && !Known.LooksLikeExchange(parts[0]) ? $"{parts[0]} (exchange)" : parts[0];
        }
    }
}
