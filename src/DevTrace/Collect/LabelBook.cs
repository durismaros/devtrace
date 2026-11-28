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

    /// <summary>
    /// Loads "address,label" lines. Blank lines, lines starting with '#' and a header row are skipped;
    /// lines whose first field is not a valid address are reported.
    /// </summary>
    public void LoadFile(string path, bool required)
    {
        if (!File.Exists(path))
        {
            if (required) Log.Warn($"Labels file {path} not found.");
            return;
        }
        int n = 0, skipped = 0, lineNo = 0;
        foreach (var raw in File.ReadLines(path))
        {
            lineNo++;
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(',', 2);
            var address = parts[0].Trim().Trim('"');
            var label = parts.Length == 2 ? parts[1].Trim().Trim('"').Trim() : "";
            if (!SolanaAddress.IsValid(address) || label.Length == 0)
            {
                if (lineNo > 1) skipped++; // the first line may be a header
                continue;
            }
            _labels[address] = label;
            n++;
        }
        Log.Info($"Loaded {n} labels from {path}." + (skipped > 0 ? $" Skipped {skipped} line(s) that are not \"address,label\"." : ""));
    }

    /// <summary>Asks the Wallet Identity API about addresses not labelled yet. Answers (including "unknown") are cached.</summary>
    public async Task ResolveAsync(IEnumerable<string> addresses)
    {
        var cached = Files.ReadJson<Dictionary<string, string?>>(_identityPath) ?? new();
        IdentityAvailable = cached.Values.Any(v => v is not null);

        var todo = addresses.Where(a => SolanaAddress.IsValid(a) && !_labels.ContainsKey(a) && !cached.ContainsKey(a)).Distinct().ToList();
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
                Log.Warn($"Exchange/entity labels skipped: {ex.Message.Split(':')[0]}. Add your own to data/labels.csv (see README).");
            }
            finally
            {
                // Keep what was resolved before a failure: those answers cost credits.
                if (cached.Count > 0) Files.WriteJsonAtomic(_identityPath, cached);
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
