using System.Buffers.Binary;
using System.Text;
using DevTrace.Util;

namespace DevTrace.Solana;

/// <summary>Token creation decoded from a pump.fun create / create_v2 instruction.</summary>
sealed record PumpCreate(string Mint, string Name, string Symbol, string Uri, string? Creator, string Version);

/// <summary>Decodes pump.fun creation instructions (Anchor/Borsh layout: 8-byte discriminator, then name, symbol, uri, creator).</summary>
static class PumpFun
{
    static readonly byte[] CreateV1 = { 24, 30, 200, 40, 5, 28, 7, 119 };
    static readonly byte[] CreateV2 = { 214, 144, 76, 236, 95, 139, 49, 180 };

    /// <param name="data">Instruction data (base58 decoded).</param>
    /// <param name="accounts">Instruction accounts; the mint is account 0 for both create and create_v2.</param>
    public static PumpCreate? TryDecodeCreate(byte[] data, IReadOnlyList<string> accounts)
    {
        if (data.Length < 8 + 12 || accounts.Count == 0) return null;
        string version;
        if (data.AsSpan(0, 8).SequenceEqual(CreateV1)) version = "create";
        else if (data.AsSpan(0, 8).SequenceEqual(CreateV2)) version = "create_v2";
        else return null;

        int offset = 8;
        if (!ReadString(data, ref offset, out var name) || !ReadString(data, ref offset, out var symbol) || !ReadString(data, ref offset, out var uri))
            return null;
        string? creator = offset + 32 <= data.Length ? Base58.Encode(data.AsSpan(offset, 32)) : null;
        return new PumpCreate(accounts[0], name, symbol, uri, creator, version);
    }

    static bool ReadString(byte[] data, ref int offset, out string value)
    {
        value = "";
        if (offset + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
        offset += 4;
        if (len < 0 || len > 2000 || offset + len > data.Length) return false;
        value = Encoding.UTF8.GetString(data, offset, len).Trim('\0').Trim();
        offset += len;
        return true;
    }
}
