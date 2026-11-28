namespace DevTrace.Tests;

public class Base58Tests
{
    [Theory]
    [InlineData(new byte[0], "")]
    [InlineData(new byte[] { 0 }, "1")]
    [InlineData(new byte[] { 0, 0, 1 }, "112")]
    [InlineData(new byte[] { 0x61 }, "2g")]
    [InlineData(new byte[] { 0x62, 0x62, 0x62 }, "a3gV")]
    public void Encodes_known_vectors(byte[] data, string expected) => Assert.Equal(expected, Base58.Encode(data));

    [Fact]
    public void Round_trips_random_32_byte_keys()
    {
        var rng = new Random(42);
        for (int i = 0; i < 200; i++)
        {
            var key = new byte[32];
            rng.NextBytes(key);
            if (i % 10 == 0) key[0] = 0; // leading zero bytes become leading '1's
            Assert.Equal(key, Base58.Decode(Base58.Encode(key)));
        }
    }

    [Theory]
    [InlineData("0OIl")]
    [InlineData("abc!")]
    [InlineData("ä")]
    public void Rejects_characters_outside_the_alphabet(string s) => Assert.Null(Base58.Decode(s));

    [Theory]
    [InlineData("11111111111111111111111111111111", true)]           // System program: 32 zero bytes
    [InlineData("So11111111111111111111111111111111111111112", true)] // wrapped SOL
    [InlineData("EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v", true)]
    [InlineData("EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGG", false)] // too short: fewer than 32 bytes
    [InlineData("0PjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v", false)] // '0' is not base58
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Validates_solana_addresses(string? address, bool valid) => Assert.Equal(valid, SolanaAddress.IsValid(address));
}

public class FmtTests
{
    [Theory]
    [InlineData(0.4, "0.4s")]
    [InlineData(89, "89s")]
    [InlineData(120, "2m")]
    [InlineData(7200, "2h")]
    [InlineData(3 * 86400, "3d")]
    [InlineData(-30, "-30s")]
    [InlineData(double.NaN, "n/a")]
    public void Formats_durations(double seconds, string expected) => Assert.Equal(expected, Fmt.Dur(seconds));

    [Fact]
    public void Shortens_addresses() => Assert.Equal("EPjF…Dt1v", Fmt.Short("EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v"));

    [Fact]
    public void Shows_missing_block_time_as_unknown()
    {
        Assert.Equal("unknown", Fmt.Time(DateTimeOffset.FromUnixTimeSeconds(0)));
        Assert.Equal("unknown", Fmt.Date(null));
        Assert.Equal("2025-10-25 01:00 UTC", Fmt.Time(new DateTimeOffset(2025, 10, 25, 1, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Cell_escapes_markdown_and_html_from_token_creators()
    {
        Assert.Equal("a \\| b", Fmt.Cell("a | b"));
        Assert.Equal("\\[click\\](http://x)", Fmt.Cell("[click](http://x)"));
        Assert.Equal("&lt;img src=x&gt;", Fmt.Cell("<img src=x>"));
        Assert.Equal("\\*\\*bold\\*\\* \\_x\\_ \\`code\\`", Fmt.Cell("**bold** _x_ `code`"));
        Assert.Equal("two lines", Fmt.Cell("two\nlines"));
        Assert.Equal("", Fmt.Cell(null));
    }

    [Fact]
    public void Cell_truncates_long_text_before_escaping()
    {
        var cell = Fmt.Cell(new string('x', 200));
        Assert.Equal(78, cell.Length);
        Assert.EndsWith("…", cell);
        // An escape sequence is never cut in half.
        Assert.Equal(new string('x', 7) + "…", Fmt.Cell(new string('x', 20), max: 10));
    }
}

public class CsvTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\")", "'=HYPERLINK(\"http://evil\")")]
    [InlineData("+1", "'+1")]
    [InlineData("-cmd", "'-cmd")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("Doge Mars", "Doge Mars")]
    [InlineData("", "")]
    public void Defuses_spreadsheet_formulas_in_text(string input, string expected) => Assert.Equal(expected, Csv.DefuseFormula(input));

    [Fact]
    public void Writes_rfc4180_rows_and_leaves_numbers_alone()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var csv = new Csv(path, "a", "b", "c", "d", "e"))
                csv.Row("x,y", "say \"hi\"", -1.5, double.NaN, true);
            var lines = File.ReadAllLines(path);
            Assert.Equal("a,b,c,d,e", lines[0]);
            Assert.Equal("\"x,y\",\"say \"\"hi\"\"\",-1.5,,1", lines[1]);
        }
        finally { File.Delete(path); }
    }
}

public class StatsTests
{
    [Fact]
    public void Computes_distribution()
    {
        var d = Stats.Of(new double[] { 5, 1, 3, 2, 4, double.NaN });
        Assert.Equal(5, d.N);
        Assert.Equal(3, d.Mean);
        Assert.Equal(1, d.Min);
        Assert.Equal(3, d.P50);
        Assert.Equal(5, d.Max);
        Assert.Equal(1.4, d.P10, 6);
    }

    [Fact]
    public void Empty_input_gives_nan() => Assert.True(double.IsNaN(Stats.Median(Array.Empty<double>())));

    [Fact]
    public void Finds_fixed_amount_levels()
    {
        var values = Enumerable.Repeat(1.72, 10).Concat(Enumerable.Repeat(1.61, 5)).Append(9.0);
        var levels = Stats.Levels(values, 0.01, top: 2);
        Assert.Equal(2, levels.Count);
        Assert.Equal(1.72, levels[0].Center, 6);
        Assert.Equal(10, levels[0].Count);
        Assert.Equal(1.61, levels[1].Center, 6);
    }

    [Fact]
    public void Top_is_ordered_by_count_then_key()
    {
        var top = Stats.Top(new[] { "b", "a", "b", "c", "a" });
        Assert.Equal(new[] { "a", "b", "c" }, top.Select(t => t.Key));
        Assert.Equal(0.4, top[0].Share, 6);
    }
}

public class FilesTests
{
    [Fact]
    public void Atomic_write_replaces_the_file_and_leaves_no_temp_files()
    {
        var dir = Directory.CreateTempSubdirectory("devtrace-files").FullName;
        try
        {
            var path = Path.Combine(dir, "state.json");
            Files.WriteJsonAtomic(path, new Dictionary<string, int> { ["a"] = 1 });
            Files.WriteJsonAtomic(path, new Dictionary<string, int> { ["a"] = 2 });
            Assert.Equal(2, Files.ReadJson<Dictionary<string, int>>(path)!["a"]);
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Unreadable_json_is_treated_as_missing()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"truncated\": ");
            Assert.Null(Files.ReadJson<Dictionary<string, int>>(path));
            Assert.Null(Files.ReadJson<Dictionary<string, int>>(path + ".missing"));
        }
        finally { File.Delete(path); }
    }
}
