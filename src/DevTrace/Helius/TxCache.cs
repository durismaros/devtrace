using System.Text.Json;
using DevTrace.Util;

namespace DevTrace.Helius;

/// <summary>
/// On-disk cache of raw jsonParsed transactions for one address (JSON lines + a small state file).
/// Shared between investigations, so a wallet or token downloaded once is never paid for again.
/// Not thread-safe: callers serialize access to one address.
/// </summary>
sealed class TxCache
{
    public sealed class State
    {
        /// <summary>Full history downloaded back to the first transaction.</summary>
        public bool Complete { get; set; }
        /// <summary>Backfill stopped at --max-tx.</summary>
        public bool Capped { get; set; }
        /// <summary>getTransactionsForAddress cursor where the backward download stopped (resume point).</summary>
        public string? BackfillToken { get; set; }
        public long NewestSlot { get; set; }

        /// <summary>Head mode (first N transactions, oldest first): cursor for the next page and whether the end was reached.</summary>
        public string? HeadToken { get; set; }
        public bool HeadExhausted { get; set; }
        public int HeadCount { get; set; }
    }

    readonly string _linesPath, _statePath;
    readonly Dictionary<string, string> _bySignature = new();
    public State Meta { get; private set; } = new();
    public string Address { get; }

    TxCache(string dir, string address)
    {
        Address = address;
        _linesPath = Path.Combine(dir, address + ".jsonl");
        _statePath = Path.Combine(dir, address + ".state.json");
    }

    public static TxCache Open(string dir, string address)
    {
        Directory.CreateDirectory(dir);
        var c = new TxCache(dir, address);
        if (File.Exists(c._linesPath))
        {
            foreach (var line in File.ReadLines(c._linesPath))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                // A truncated last line from an interrupted run does not parse and is skipped.
                if (Identify(line) is { } id) c._bySignature[id.Signature] = line;
            }
        }
        c.Meta = Files.ReadJson<State>(c._statePath) ?? new State();
        return c;
    }

    public static bool Exists(string dir, string address) => File.Exists(Path.Combine(dir, address + ".jsonl"));

    public int Count => _bySignature.Count;
    /// <summary>True when the download state says the first transactions (head) of this address are present.</summary>
    public bool HasHead => Meta.Complete || Meta.HeadExhausted || Meta.HeadCount > 0;
    public bool Contains(string signature) => _bySignature.ContainsKey(signature);
    public IEnumerable<string> Lines => _bySignature.Values;

    /// <summary>Adds transactions not cached yet; returns how many were new.</summary>
    public int Add(IEnumerable<string> rawTransactions)
    {
        var fresh = new List<string>();
        foreach (var raw in rawTransactions)
        {
            if (Identify(raw) is not { } id || _bySignature.ContainsKey(id.Signature)) continue;
            // JSON lines need one transaction per line; re-serialize compactly if the source was pretty-printed.
            var line = raw.Contains('\n') ? Compact(raw) : raw;
            _bySignature[id.Signature] = line;
            fresh.Add(line);
            if (id.Slot > Meta.NewestSlot) Meta.NewestSlot = id.Slot;
        }
        if (fresh.Count > 0) File.AppendAllLines(_linesPath, fresh);
        return fresh.Count;
    }

    public void Save() => Files.WriteJsonAtomic(_statePath, Meta);

    static (string Signature, long Slot)? Identify(string raw)
    {
        try
        {
            using var d = JsonDocument.Parse(raw);
            var sig = d.RootElement.Path("transaction")?.Arr("signatures").Select(s => s.ValueKind == JsonValueKind.String ? s.GetString() : null).FirstOrDefault();
            return sig is null ? null : (sig, d.RootElement.Long("slot"));
        }
        catch (JsonException) { return null; }
    }

    static string Compact(string raw)
    {
        using var d = JsonDocument.Parse(raw);
        return JsonSerializer.Serialize(d.RootElement);
    }
}
