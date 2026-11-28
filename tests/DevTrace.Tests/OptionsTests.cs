namespace DevTrace.Tests;

public class OptionsTests
{
    const string Dev = "5KhMUK6yK6FtDkXVmS5Tdy3Jnkd8yuRuUKWQKmGua1WV";
    const string Mint = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";

    static Options Parse(params string[] args) => Options.Parse(args);

    [Fact]
    public void Defaults_to_run_with_documented_values()
    {
        var o = Parse(Dev);
        Assert.Equal(Command.Run, o.Command);
        Assert.Equal(Dev, o.Dev);
        Assert.True(o.Online);
        Assert.Equal(300, o.TokenTx);
        Assert.Equal(3, o.Deep);
        Assert.Equal(80, o.MaxFunding);
        Assert.Equal(150_000, o.MaxTx);
        Assert.Equal(8, o.Rps);
        Assert.Equal(Path.Combine("data", Dev), o.OutputDir);
    }

    [Fact]
    public void Report_command_is_offline()
    {
        var o = Parse("report", Dev, "--data", "/tmp/x");
        Assert.Equal(Command.Report, o.Command);
        Assert.False(o.Online);
        Assert.Equal(Path.Combine("/tmp/x", Dev), o.OutputDir);
    }

    [Fact]
    public void Accepts_inline_values_and_flags()
    {
        var o = Parse(Dev, "--max-tokens=200", "--token-tx", "150", "--no-offchain", "--out=/tmp/out", $"--quote-price={Mint}=0.5", "--rps", "2.5");
        Assert.Equal(200, o.MaxTokens);
        Assert.Equal(150, o.TokenTx);
        Assert.False(o.OffChain);
        Assert.Equal("/tmp/out", o.OutputDir);
        Assert.Equal(0.5, o.QuotePrices[Mint]);
        Assert.Equal(2.5, o.Rps);
    }

    [Fact]
    public void Token_tx_is_raised_to_the_minimum() => Assert.Equal(Options.MinTokenTx, Parse(Dev, "--token-tx", "5").TokenTx);

    [Fact]
    public void Api_key_comes_from_the_environment_unless_given()
    {
        Assert.Equal("env", Options.Parse(new[] { Dev }, "env").ApiKey);
        Assert.Equal("cli", Options.Parse(new[] { Dev, "--key", "cli" }, "env").ApiKey);
        Assert.Null(Options.Parse(new[] { Dev }, "  ").ApiKey);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_needs_no_wallet(string flag) => Assert.Equal(Command.Help, Parse(flag).Command);

    [Fact]
    public void Version_needs_no_wallet() => Assert.Equal(Command.Version, Parse("--version").Command);

    [Theory]
    [InlineData(new string[0], "Missing the dev wallet")]
    [InlineData(new[] { "not-an-address" }, "not a valid Solana address")]
    [InlineData(new[] { "0OIl0OIl0OIl0OIl0OIl0OIl0OIl0OIl" }, "not a valid Solana address")]
    [InlineData(new[] { Dev, "--max-tokens" }, "needs a value")]
    [InlineData(new[] { Dev, "--max-tokens", "lots" }, "expects a whole number")]
    [InlineData(new[] { Dev, "--concurrency", "0" }, "at least 1")]
    [InlineData(new[] { Dev, "--rps", "-1" }, "greater than 0")]
    [InlineData(new[] { Dev, "--bogus" }, "Unknown option")]
    [InlineData(new[] { "analyse", Dev }, "Unknown command")]
    [InlineData(new[] { Dev, "--quote-price", "nope" }, "--quote-price")]
    [InlineData(new[] { Dev, "--no-offchain=1" }, "does not take a value")]
    public void Rejects_bad_input_with_a_clear_message(string[] args, string message)
    {
        var ex = Assert.Throws<UsageException>(() => Options.Parse(args));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void Version_is_semver() => Assert.Matches(@"^\d+\.\d+\.\d+", Options.Version);
}
