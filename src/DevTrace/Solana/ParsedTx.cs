using System.Buffers.Binary;
using System.Text.Json;
using DevTrace.Util;

namespace DevTrace.Solana;

/// <summary>A native SOL movement made by the System program (transfer or account creation).</summary>
sealed record SolMove(string From, string To, long Lamports, bool TopLevel, string ParentProgram, bool CreatesAccount)
{
    public double Sol => Lamports / 1e9;
}

/// <summary>
/// Everything this tool needs from one raw jsonParsed transaction, extracted once so the JSON can be released.
/// Works for both getTransactionsForAddress items and getTransaction results.
/// </summary>
sealed class ParsedTx
{
    public required string Signature { get; init; }
    public long Slot { get; init; }
    /// <summary>Position inside the block (only known from getTransactionsForAddress; -1 otherwise).</summary>
    public int Index { get; init; } = -1;
    public DateTimeOffset Time { get; init; }
    /// <summary>False for very old transactions without a block time (Time is then the Unix epoch).</summary>
    public bool HasTime { get; init; }
    public bool Failed { get; init; }
    public long FeeLamports { get; init; }
    public string FeePayer { get; init; } = "";
    public List<string> Signers { get; } = new();

    /// <summary>Top-level instruction program ids, in order.</summary>
    public List<string> TopPrograms { get; } = new();
    /// <summary>Every program invoked, including CPIs.</summary>
    public HashSet<string> Programs { get; } = new();
    /// <summary>Anchor instruction names from the logs ("Program log: Instruction: Buy" → "Buy").</summary>
    public HashSet<string> LogInstructions { get; } = new();

    public List<SolMove> SolMoves { get; } = new();
    public List<(string Mint, string ParentProgram)> InitializedMints { get; } = new();
    public List<PumpCreate> PumpCreates { get; } = new();
    public long? ComputeUnitLimit { get; private set; }
    public long? ComputeUnitPriceMicroLamports { get; private set; }
    public long ComputeUnitsConsumed { get; private set; }

    /// <summary>Native lamport change per account key.</summary>
    public Dictionary<string, long> NativeDeltas { get; } = new();
    /// <summary>Token change per owner and mint, in UI units (decimals applied).</summary>
    public Dictionary<string, Dictionary<string, double>> TokenDeltas { get; } = new();

    public double PriorityFeeSol => ComputeUnitPriceMicroLamports is { } p ? p * (ComputeUnitLimit ?? 200_000) / 1e15 : 0;

    /// <summary>Net SOL change of an owner: native lamports plus wrapped SOL in its token accounts.</summary>
    public double SolDelta(string owner) =>
        NativeDeltas.GetValueOrDefault(owner) / 1e9 + TokenDelta(owner, Known.Wsol);

    public double TokenDelta(string owner, string mint) =>
        TokenDeltas.TryGetValue(owner, out var m) ? m.GetValueOrDefault(mint) : 0;

    /// <summary>Owners whose balance of <paramref name="mint"/> changed.</summary>
    public IEnumerable<(string Owner, double Delta)> HoldersChanged(string mint) =>
        TokenDeltas.Where(kv => kv.Value.TryGetValue(mint, out var d) && d != 0).Select(kv => (kv.Key, kv.Value[mint]));

    public bool IsSigner(string address) => Signers.Contains(address);

    /// <summary>
    /// Signers that are wallets: excludes keypairs created in this transaction (new mints, new accounts).
    /// Two or more of them in one transaction means one party holds all their keys.
    /// </summary>
    public IEnumerable<string> WalletSigners()
    {
        var created = SolMoves.Where(m => m.CreatesAccount).Select(m => m.To).Concat(InitializedMints.Select(m => m.Mint)).ToHashSet();
        return Signers.Where(s => !created.Contains(s));
    }

    /// <summary>Top-level SOL transfers sent by <paramref name="from"/> to other wallets (tool fees, tips, payments), excluding account creation.</summary>
    public IEnumerable<SolMove> TopLevelPaymentsFrom(string from) =>
        SolMoves.Where(m => m.TopLevel && !m.CreatesAccount && m.From == from && m.To != from);

    // ---------------------------------------------------------------- decoding

    public static ParsedTx? Decode(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        var tx = root.Get("transaction");
        var meta = root.Get("meta");
        if (tx is null || meta is null) return null;
        var message = tx.Value.Get("message");
        if (message is null) return null;

        var keys = message.Value.Arr("accountKeys").Select(k => k.ValueKind == JsonValueKind.String
            ? (Key: k.GetString()!, Signer: false)
            : (Key: k.Str("pubkey") ?? "", Signer: k.Bool("signer"))).ToList();

        var p = new ParsedTx
        {
            Signature = tx.Value.Arr("signatures").FirstOrDefault().GetString() ?? "",
            Slot = root.Long("slot"),
            Index = (int)root.Long("transactionIndex", -1),
            Time = DateTimeOffset.FromUnixTimeSeconds(root.Long("blockTime")),
            HasTime = root.Long("blockTime") > 0,
            Failed = meta.Value.Has("err"),
            FeeLamports = meta.Value.Long("fee"),
            FeePayer = keys.Count > 0 ? keys[0].Key : "",
        };
        p.Signers.AddRange(keys.Where(k => k.Signer).Select(k => k.Key));
        p.ComputeUnitsConsumed = meta.Value.Long("computeUnitsConsumed");

        // Native balance deltas.
        var pre = meta.Value.Arr("preBalances").Select(e => e.GetInt64()).ToList();
        var post = meta.Value.Arr("postBalances").Select(e => e.GetInt64()).ToList();
        for (int i = 0; i < keys.Count && i < pre.Count && i < post.Count; i++)
            if (post[i] != pre[i]) p.NativeDeltas[keys[i].Key] = p.NativeDeltas.GetValueOrDefault(keys[i].Key) + post[i] - pre[i];

        // Token balance deltas per owner and mint.
        void Apply(JsonElement bal, int sign)
        {
            var owner = bal.Str("owner");
            var mint = bal.Str("mint");
            var amount = bal.Get("uiTokenAmount");
            if (owner is null || mint is null || amount is null) return;
            if (!double.TryParse(amount.Value.Str("amount"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rawAmount)) return;
            double ui = rawAmount / Math.Pow(10, amount.Value.Long("decimals"));
            if (!p.TokenDeltas.TryGetValue(owner, out var m)) p.TokenDeltas[owner] = m = new();
            m[mint] = m.GetValueOrDefault(mint) + sign * ui;
        }
        foreach (var b in meta.Value.Arr("preTokenBalances")) Apply(b, -1);
        foreach (var b in meta.Value.Arr("postTokenBalances")) Apply(b, +1);
        foreach (var m in p.TokenDeltas.Values)
            foreach (var mint in m.Where(kv => Math.Abs(kv.Value) < 1e-12).Select(kv => kv.Key).ToList()) m.Remove(mint);

        // Instructions: top level, then inner (CPI) grouped under the top-level instruction index.
        var top = message.Value.Arr("instructions").ToList();
        for (int i = 0; i < top.Count; i++)
        {
            var programId = ProgramOf(top[i], keys);
            p.TopPrograms.Add(programId);
            p.ReadInstruction(top[i], programId, topLevel: true, parentProgram: programId);
        }
        foreach (var group in meta.Value.Arr("innerInstructions"))
        {
            int idx = (int)group.Long("index");
            string parent = idx >= 0 && idx < p.TopPrograms.Count ? p.TopPrograms[idx] : "";
            foreach (var ix in group.Arr("instructions"))
                p.ReadInstruction(ix, ProgramOf(ix, keys), topLevel: false, parentProgram: parent);
        }

        foreach (var line in meta.Value.Arr("logMessages"))
        {
            var s = line.GetString();
            const string marker = "Program log: Instruction: ";
            if (s is not null && s.StartsWith(marker, StringComparison.Ordinal)) p.LogInstructions.Add(s[marker.Length..].Trim());
        }
        return p;
    }

    static string ProgramOf(JsonElement ix, List<(string Key, bool Signer)> keys)
    {
        if (ix.Str("programId") is { } id) return id;
        long idx = ix.Long("programIdIndex", -1);
        return idx >= 0 && idx < keys.Count ? keys[(int)idx].Key : "";
    }

    void ReadInstruction(JsonElement ix, string programId, bool topLevel, string parentProgram)
    {
        Programs.Add(programId);
        var parsed = ix.Get("parsed");
        if (parsed is { ValueKind: JsonValueKind.Object } pr)
        {
            string type = pr.Str("type") ?? "";
            var info = pr.Get("info");
            if (info is null) return;
            var i = info.Value;
            if (programId == Known.SystemProgram)
            {
                switch (type)
                {
                    case "transfer" or "transferWithSeed":
                        Add(i.Str("source"), i.Str("destination"), i.Long("lamports"), false);
                        break;
                    case "createAccount" or "createAccountWithSeed":
                        Add(i.Str("source"), i.Str("newAccount"), i.Long("lamports"), true);
                        break;
                }
            }
            else if (programId is Known.TokenProgram or Known.Token2022 && type is "initializeMint" or "initializeMint2")
            {
                if (i.Str("mint") is { } mint) InitializedMints.Add((mint, parentProgram));
            }
            return;
        }

        // Not parsed by the node: decode the programs we care about from raw data.
        if (ix.Str("data") is not { } data58) return;
        if (programId == Known.ComputeBudget)
        {
            var d = Base58.Decode(data58);
            // SetComputeUnitLimit (2, u32) and SetComputeUnitPrice (3, u64), little-endian.
            if (d is { Length: >= 5 } && d[0] == 2) ComputeUnitLimit = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(1));
            else if (d is { Length: >= 9 } && d[0] == 3) ComputeUnitPriceMicroLamports = (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(1)), long.MaxValue);
        }
        else if (programId == Known.PumpFun)
        {
            var d = Base58.Decode(data58);
            var accounts = ix.Arr("accounts").Select(a => a.GetString() ?? "").ToList();
            if (d is not null && PumpFun.TryDecodeCreate(d, accounts) is { } create) PumpCreates.Add(create);
        }

        void Add(string? from, string? to, long lamports, bool creates)
        {
            if (from is null || to is null || lamports <= 0) return;
            SolMoves.Add(new SolMove(from, to, lamports, topLevel, parentProgram, creates));
        }
    }
}
