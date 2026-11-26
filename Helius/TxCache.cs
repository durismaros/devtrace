using System.Text.Json;
using DevTrace.Util;

namespace DevTrace.Helius;

/// <summary>
/// On-disk cache of raw jsonParsed transactions for one address (JSON lines + a small state file).
/// Shared between investigations, so a wallet or token downloaded once is never paid for again.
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
                var sig = SignatureOf(line);
                if (sig is not null) c._bySignature[sig] = line; // a truncated last line from an interrupted run is skipped
            }
        }
        if (File.Exists(c._statePath))
            c.Meta = JsonSerializer.Deserialize<State>(File.ReadAllText(c._statePath)) ?? new State();
        return c;
    }

    public static bool Exists(string dir, string address) => File.Exists(Path.Combine(dir, address + ".jsonl"));

    public int Count => _bySignature.Count;
    public bool Contains(string signature) => _bySignature.ContainsKey(signature);
    public IEnumerable<string> Lines => _bySignature.Values;

    /// <summary>Adds transactions not cached yet; returns how many were new.</summary>
    public int Add(IEnumerable<string> rawTransactions)
    {
        var fresh = new List<string>();
        foreach (var raw in rawTransactions)
        {
            var sig = SignatureOf(raw);
            if (sig is null || _bySignature.ContainsKey(sig)) continue;
            _bySignature[sig] = raw;
            fresh.Add(raw);
            long slot = SlotOf(raw);
            if (slot > Meta.NewestSlot) Meta.NewestSlot = slot;
        }
        if (fresh.Count > 0) File.AppendAllLines(_linesPath, fresh);
        return fresh.Count;
    }

    public void Save() => File.WriteAllText(_statePath, JsonSerializer.Serialize(Meta, Json.Indented));

    static string? SignatureOf(string raw)
    {
        try
        {
            using var d = JsonDocument.Parse(raw);
            return d.RootElement.Path("transaction")?.Arr("signatures").FirstOrDefault().GetString();
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    static long SlotOf(string raw)
    {
        using var d = JsonDocument.Parse(raw);
        return d.RootElement.Long("slot");
    }
}
