using System.Net;
using DevTrace.Collect;

namespace DevTrace.Tests;

public class XLinkTests
{
    [Theory]
    [InlineData("https://x.com/elonmusk/status/1849000000000000000", "status", "elonmusk")]
    [InlineData("https://twitter.com/cb_doge/status/1849000000000000000?s=20", "status", "cb_doge")]
    [InlineData("https://x.com/i/status/1849000000000000000", "status", null)]
    [InlineData("https://x.com/i/web/status/1849000000000000000", "status", null)]
    [InlineData("https://www.x.com/pumpdotfun", "profile", "pumpdotfun")]
    [InlineData("@devlaunches", "profile", "devlaunches")]
    [InlineData("https://x.com/i/communities/1234567890", "community", null)]
    [InlineData("https://x.com/search?q=doge", "search", null)]
    [InlineData("https://t.me/somegroup", "other", null)]
    public void Parses_links(string input, string kind, string? handle)
    {
        var x = Metadata.ParseX(input)!;
        Assert.Equal(kind, x.Kind);
        Assert.Equal(handle, x.Handle);
    }

    [Fact]
    public void Status_id_gives_the_exact_post_time()
    {
        var posted = new DateTimeOffset(2025, 10, 25, 1, 0, 0, TimeSpan.Zero);
        long id = (posted.ToUnixTimeMilliseconds() - 1288834974657) << 22;
        var x = Metadata.ParseX($"https://x.com/someone/status/{id}")!;
        Assert.Equal(posted, x.TweetTime);
    }

    [Fact]
    public void Empty_is_no_link() => Assert.Null(Metadata.ParseX("  "));
}

public class MetadataUrlTests
{
    [Theory]
    [InlineData("https://ipfs.io/ipfs/Qm123", true)]
    [InlineData("http://example.com/meta.json", true)]
    [InlineData("https://8.8.8.8/x", true)]
    [InlineData("http://localhost:8080/x", false)]
    [InlineData("http://127.0.0.1/x", false)]
    [InlineData("http://10.0.0.5/x", false)]
    [InlineData("http://192.168.1.1/admin", false)]
    [InlineData("http://172.20.0.1/x", false)]
    [InlineData("http://169.254.169.254/latest/meta-data", false)]
    [InlineData("http://[::1]/x", false)]
    [InlineData("http://printer.local/x", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("ftp://example.com/x", false)]
    [InlineData("not a url", false)]
    public void Only_public_http_urls_are_fetched(string url, bool allowed) => Assert.Equal(allowed, Metadata.IsPublicHttpUrl(url));

    [Theory]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("100.64.0.1", false)]
    public void Classifies_ip_addresses(string ip, bool isPublic) => Assert.Equal(isPublic, Metadata.IsPublicIp(IPAddress.Parse(ip)));

    [Fact]
    public void Ipfs_uris_fall_back_to_public_gateways()
    {
        var urls = Metadata.Candidates("ipfs://QmAbc/meta.json").ToList();
        Assert.Contains("https://ipfs.io/ipfs/QmAbc/meta.json", urls);
        Assert.Contains("https://dweb.link/ipfs/QmAbc/meta.json", urls);
        Assert.DoesNotContain("ipfs://QmAbc/meta.json", urls);
    }

    [Fact]
    public void Gateway_url_is_tried_first_then_the_others()
    {
        var urls = Metadata.Candidates("https://gateway.pinata.cloud/ipfs/QmAbc").ToList();
        Assert.Equal("https://gateway.pinata.cloud/ipfs/QmAbc", urls[0]);
        Assert.Equal(3, urls.Count);
    }

    [Fact]
    public void Arweave_and_private_urls()
    {
        Assert.Equal(new[] { "https://arweave.net/abc" }, Metadata.Candidates("ar://abc"));
        Assert.Empty(Metadata.Candidates("http://127.0.0.1/meta.json"));
    }
}
