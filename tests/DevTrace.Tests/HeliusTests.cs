using DevTrace.Helius;

namespace DevTrace.Tests;

public class RpcUrlTests
{
    [Theory]
    [InlineData(null, "https://mainnet.helius-rpc.com/?api-key=k")]
    [InlineData("http://127.0.0.1:8765", "http://127.0.0.1:8765/?api-key=k")]
    [InlineData("https://rpc.example/", "https://rpc.example/?api-key=k")]
    [InlineData("https://rpc.example/?foo=1", "https://rpc.example/?foo=1&api-key=k")]
    [InlineData("https://rpc.example/?api-key=own", "https://rpc.example/?api-key=own")]
    public void Attaches_the_key_once(string? custom, string expected) => Assert.Equal(expected, HeliusClient.RpcUrl(custom, "k"));

    [Fact]
    public void Escapes_the_key() => Assert.EndsWith("api-key=a%2Bb%26c", HeliusClient.RpcUrl(null, "a+b&c"));
}

public sealed class TxCacheTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("devtrace-cache").FullName;

    static string Tx(string sig, long slot, bool pretty = false)
    {
        var json = $$$"""{"slot":{{{slot}}},"transaction":{"signatures":["{{{sig}}}"],"message":{"accountKeys":[],"instructions":[]}},"meta":{"err":null}}""";
        return pretty ? json.Replace(",", ",\n  ") : json;
    }

    [Fact]
    public void Deduplicates_and_tracks_the_newest_slot()
    {
        var c = TxCache.Open(_dir, "addr");
        Assert.Equal(2, c.Add(new[] { Tx("a", 10), Tx("b", 30), Tx("a", 10) }));
        Assert.Equal(0, c.Add(new[] { Tx("b", 30) }));
        Assert.Equal(2, c.Count);
        Assert.Equal(30, c.Meta.NewestSlot);
        Assert.True(c.Contains("a"));
    }

    [Fact]
    public void Survives_a_reopen_a_truncated_line_and_a_corrupt_state_file()
    {
        var c = TxCache.Open(_dir, "addr");
        c.Add(new[] { Tx("a", 10), Tx("b", 11, pretty: true) });
        c.Meta.HeadCount = 2;
        c.Save();
        File.AppendAllText(Path.Combine(_dir, "addr.jsonl"), """{"slot":12,"transac""");

        var reopened = TxCache.Open(_dir, "addr");
        Assert.Equal(2, reopened.Count);
        Assert.True(reopened.HasHead);
        Assert.All(File.ReadAllLines(Path.Combine(_dir, "addr.jsonl")).Take(2), l => Assert.StartsWith("{", l));

        File.WriteAllText(Path.Combine(_dir, "addr.state.json"), "{\"Complete\": tr");
        var recovered = TxCache.Open(_dir, "addr");
        Assert.Equal(2, recovered.Count);
        Assert.False(recovered.HasHead);
    }

    public void Dispose() => Directory.Delete(_dir, true);
}
