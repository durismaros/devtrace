namespace DevTrace.Util;

static class Base58
{
    const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    static readonly int[] Index = BuildIndex();

    static int[] BuildIndex()
    {
        var idx = Enumerable.Repeat(-1, 128).ToArray();
        for (int i = 0; i < Alphabet.Length; i++) idx[Alphabet[i]] = i;
        return idx;
    }

    /// <summary>Decodes a base58 string; returns null if it contains invalid characters.</summary>
    public static byte[]? Decode(string s)
    {
        if (s.Length == 0) return Array.Empty<byte>();
        // Base-256 big-endian accumulator, multiplied by 58 per input char.
        var bytes = new List<byte>(s.Length);
        foreach (char c in s)
        {
            if (c >= 128 || Index[c] < 0) return null;
            int carry = Index[c];
            for (int j = bytes.Count - 1; j >= 0; j--)
            {
                carry += bytes[j] * 58;
                bytes[j] = (byte)(carry & 0xff);
                carry >>= 8;
            }
            while (carry > 0)
            {
                bytes.Insert(0, (byte)(carry & 0xff));
                carry >>= 8;
            }
        }
        int leadingZeros = s.TakeWhile(c => c == '1').Count();
        var result = new byte[leadingZeros + bytes.Count];
        bytes.CopyTo(result, leadingZeros);
        return result;
    }

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var digits = new List<int> { 0 };
        foreach (byte b in data)
        {
            int carry = b;
            for (int j = 0; j < digits.Count; j++)
            {
                carry += digits[j] << 8;
                digits[j] = carry % 58;
                carry /= 58;
            }
            while (carry > 0) { digits.Add(carry % 58); carry /= 58; }
        }
        int zeros = 0;
        while (zeros < data.Length && data[zeros] == 0) zeros++;
        var sb = new System.Text.StringBuilder(new string('1', zeros));
        bool allZero = data.Length == zeros;
        if (!allZero) for (int i = digits.Count - 1; i >= 0; i--) sb.Append(Alphabet[digits[i]]);
        return sb.ToString();
    }
}
