namespace DevTrace.Util;

static class SolanaAddress
{
    /// <summary>True for a base58 string that decodes to a 32-byte public key.</summary>
    public static bool IsValid(string? s) => s is { Length: >= 32 and <= 44 } && Base58.Decode(s) is { Length: 32 };
}
