namespace DevTrace.Solana;

/// <summary>Well-known program ids, mints and accounts.</summary>
static class Known
{
    public const string SystemProgram = "11111111111111111111111111111111";
    public const string ComputeBudget = "ComputeBudget111111111111111111111111111111";
    public const string TokenProgram = "TokenkegQfeZyiNwAJbNbGKPFXCWuBvf9Ss623VQ5DA";
    public const string Token2022 = "TokenzQdBNbLqP5VEhdkAS6EPFLC1PHnBqCXEpPxuEb";
    public const string AssociatedToken = "ATokenGPvbdGVxr1b2hvZbsiqW5xWH25efTNsLJA8knL";

    public const string PumpFun = "6EF8rrecthR5Dkzon8Nwu78hRvfCKubJ14M5uBEwF6P";
    public const string PumpSwap = "pAMMBay6oceH9fJKBRHGP5D4bD4sWpmSwMn52FMfXEA";
    public const string PumpFees = "pfeeUxB6jkeY1Hxd7CsFCAjcbHA9rWtchMGdZ6VojVZ";

    public const string Wsol = "So11111111111111111111111111111111111111112";
    public const string Usdc = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";
    public const string Usdt = "Es9vMFrzaCERmJfrF4H2FYD4KCoNkY11McCe8BenwNYB";
    public const string Usd1 = "USD1ttGY1N17NEEHLmELoaybftRBUSErhqYiQzvEmuB";

    public static readonly HashSet<string> StableMints = new() { Usdc, Usdt, Usd1 };

    /// <summary>Programs whose instructions say nothing about strategy; ignored in fingerprints.</summary>
    public static readonly HashSet<string> Plumbing = new() { SystemProgram, ComputeBudget, TokenProgram, Token2022, AssociatedToken, "MemoSq4gqABAXKb96qnH8TysNcWxMyWCqXgDLGmfcHr" };

    /// <summary>Venues where a migrated token trades. A launch-token trade here means it left the bonding curve.</summary>
    public static readonly HashSet<string> AmmPrograms = new()
    {
        PumpSwap,
        "675kPX9MHTjS2zt1qfr1NYHuzeLXfQM9H24wFSUt1Mp8", // Raydium AMM v4
        "CPMMoo8L3F4NbTegBCKVNunggL7H1ZpdTHKxQB5qKP1C", // Raydium CPMM
        "CAMMCzo5YL8w4VFF8KVHrK22GGUsp5VTaW7grrKgrWqK", // Raydium CLMM
        "whirLbMiicVdio4qvUfM5KAg6Ct8VwpYzGff3uctyCc", // Orca Whirlpool
        "LBUZKhRxPF3XUpBCjp4YzTKgLccjZhTSDM9YuVaPwxo", // Meteora DLMM
    };

    public static readonly Dictionary<string, string> ProgramNames = new()
    {
        [SystemProgram] = "System",
        [ComputeBudget] = "ComputeBudget",
        [TokenProgram] = "SPL Token",
        [Token2022] = "Token-2022",
        [AssociatedToken] = "Associated Token",
        [PumpFun] = "pump.fun",
        [PumpSwap] = "PumpSwap AMM",
        [PumpFees] = "pump.fun fees",
        ["675kPX9MHTjS2zt1qfr1NYHuzeLXfQM9H24wFSUt1Mp8"] = "Raydium AMM v4",
        ["CPMMoo8L3F4NbTegBCKVNunggL7H1ZpdTHKxQB5qKP1C"] = "Raydium CPMM",
        ["CAMMCzo5YL8w4VFF8KVHrK22GGUsp5VTaW7grrKgrWqK"] = "Raydium CLMM",
        ["LanMV9sAd7wArD4vJFi2qDdfnVhFxYSUg6eADduJ3uj"] = "Raydium LaunchLab",
        ["JUP6LkbZbjS1jKKwapdHNy74zcZ3tLUZoi5QNyVTaV4"] = "Jupiter v6",
        ["whirLbMiicVdio4qvUfM5KAg6Ct8VwpYzGff3uctyCc"] = "Orca Whirlpool",
        ["LBUZKhRxPF3XUpBCjp4YzTKgLccjZhTSDM9YuVaPwxo"] = "Meteora DLMM",
        ["MemoSq4gqABAXKb96qnH8TysNcWxMyWCqXgDLGmfcHr"] = "Memo",
    };

    /// <summary>Jito tip accounts.</summary>
    public static readonly HashSet<string> JitoTips = new()
    {
        "96gYZGLnJYVFmbjzopPSU6QiEV5fGqZNyN9nmNhvrZU5", "HFqU5x63VTqvQss8hp11i4wVV8bD44PvwucfZ2bU7gRe",
        "Cw8CFyM9FkoMi7K7Crf6HNQqf4uEMzpKw6QNghXLvLkY", "ADaUMid9yfUytqMBgopwjb2DTLSokTSzL1zt6iGPaS49",
        "DfXygSm4jCyNCybVYYK6DwvWqjKee8pbDmJGcLWNDXjh", "ADuUkR4vqLUMWXxW9gh6D6L8pMSawimctcNZ5pGwDcEt",
        "DttWaMuVvTiduZRnguLF7jNxTgiMBZ1hyAumKUiL2KRL", "3AVi9Tg9Uo68tJfuvoKvqKNWKkC5wPdSSdeBnizKZ6jT",
    };

    public static string ProgramName(string id) => ProgramNames.TryGetValue(id, out var n) ? n : Util.Fmt.Short(id);
}
