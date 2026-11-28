using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Tests;

static class Fixtures
{
    public static readonly DateTimeOffset T0 = new(2025, 10, 25, 1, 0, 0, TimeSpan.Zero);
    public const string Mint = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";

    public static Leg Leg(double tokenDelta, double solDelta, string wallet = "w", Dictionary<string, double>? other = null, bool pure = false, string? counterparty = null,
        double fee = 0, List<(string To, double Sol)>? payments = null, int seconds = 0) =>
        new(Mint, wallet, true, tokenDelta, solDelta, fee, other ?? new(), payments ?? new(), $"sig{seconds}", 1000 + seconds, 0, T0.AddSeconds(seconds), pure, counterparty, false);

    public static Trade Trade(double tokens, double sol, int seconds) =>
        new(Leg(tokens, -sol, seconds: seconds), Side.Buy, tokens, sol, -sol, "SOL");

    public static Launch Launch(int i, params (string To, double Sol)[] payments) => new()
    {
        Mint = $"mint{i}",
        Signature = $"create{i}",
        Slot = 1000 + i * 100,
        Index = 0,
        Time = T0.AddMinutes(10 * i),
        Launchpad = Known.PumpFun,
        Payments = payments.ToList(),
    };
}

public class PricingTests
{
    [Fact]
    public void Values_a_sol_buy_without_fees_and_tips()
    {
        var pricing = new Pricing();
        var leg = Fixtures.Leg(tokenDelta: 1_000_000, solDelta: -1.03, fee: 0.005, payments: new() { ("tool", 0.025) });
        var trade = Assert.IsType<Trade>(pricing.Value(leg, out var unpriced));
        Assert.False(unpriced);
        Assert.Equal(Side.Buy, trade.Side);
        Assert.Equal(1.0, trade.SolValue, 9);   // what went into the market
        Assert.Equal(-1.03, trade.NetSol, 9);   // what the wallet paid in total
        Assert.Equal("SOL", trade.Quote);
    }

    [Fact]
    public void Values_a_quote_token_sell_with_observed_prices()
    {
        const string quote = "pumpQuote";
        var pricing = new Pricing();
        pricing.Quotes.Add(quote);
        pricing.Symbols[quote] = "PUMP";
        pricing.AddPoints(Enumerable.Range(0, 5).Select(i => new PricePoint(quote, Fixtures.T0.ToUnixTimeSeconds() + i, 0.0001)));
        var leg = Fixtures.Leg(tokenDelta: -500, solDelta: 0, other: new() { [quote] = 10_000 });
        var trade = Assert.IsType<Trade>(pricing.Value(leg, out _));
        Assert.Equal(Side.Sell, trade.Side);
        Assert.Equal(1.0, trade.SolValue, 9);
        Assert.Equal("PUMP", trade.Quote);
    }

    [Fact]
    public void Unknown_quote_is_unpriced_and_other_tokens_are_not_trades()
    {
        var pricing = new Pricing();
        pricing.Quotes.Add("noPrice");
        Assert.Null(pricing.Value(Fixtures.Leg(100, 0, other: new() { ["noPrice"] = -5 }), out var unpriced));
        Assert.True(unpriced);
        Assert.Null(pricing.Value(Fixtures.Leg(100, -1, other: new() { ["randomToken"] = -5 }), out unpriced));
        Assert.False(unpriced);
    }

    [Fact]
    public void Pure_transfer_is_a_token_move()
    {
        var move = Assert.IsType<TokenMove>(new Pricing().Value(Fixtures.Leg(-100, 0, wallet: "a", pure: true, counterparty: "b"), out _));
        Assert.Equal(("a", "b", 100.0), (move.From, move.To, move.Tokens));
    }

    [Fact]
    public void Stablecoins_use_the_fallback_price_until_enough_swaps_are_seen()
    {
        var pricing = new Pricing();
        pricing.SetFallback(Known.Usdc, 1 / 200.0);
        Assert.Equal(200, pricing.UsdPerSol(Fixtures.T0), 6);
        pricing.AddPoints(Enumerable.Range(0, 3).Select(i => new PricePoint(Known.Usdc, Fixtures.T0.ToUnixTimeSeconds() + i, 1 / 150.0)));
        Assert.Equal(150, pricing.UsdPerSol(Fixtures.T0), 6);
    }
}

public class RobustPeakTests
{
    [Fact]
    public void One_mispriced_trade_cannot_set_the_peak()
    {
        // 10 trades at 1e-8 SOL/token, one at 100x that price.
        var trades = Enumerable.Range(0, 10).Select(i => Fixtures.Trade(10_000_000, 0.1, i)).ToList();
        trades.Insert(5, Fixtures.Trade(10_000_000, 10, 100));
        var (mcap, _) = MarketBuilder.RobustPeak(trades, supply: 1_000_000_000);
        Assert.Equal(10, mcap, 6);
    }

    [Fact]
    public void Dust_trades_are_ignored()
    {
        var trades = new List<Trade> { Fixtures.Trade(1, 0.001, 0), Fixtures.Trade(10_000_000, 0.1, 1) };
        var (mcap, time) = MarketBuilder.RobustPeak(trades, supply: 1_000_000_000);
        Assert.Equal(10, mcap, 6);
        Assert.Equal(Fixtures.T0.AddSeconds(1), time);
    }

    [Fact]
    public void No_trades_no_peak() => Assert.Equal((0.0, (DateTimeOffset?)null), MarketBuilder.RobustPeak(new List<Trade>(), 1e9));
}

public class CommonControlTests
{
    [Fact]
    public void Pairs_are_counted_and_hub_signers_ignored()
    {
        var obs = new List<CoSignObs>
        {
            new("a", "b", "s1", Fixtures.T0.AddSeconds(5)),
            new("a", "b", "s2", Fixtures.T0),
            new("a", "b", "s2", Fixtures.T0), // the same transaction seen in two histories
        };
        for (int i = 0; i < CommonControl.HubPartners + 5; i++) obs.Add(new("hub", $"user{i:00}", $"h{i}", Fixtures.T0));

        var cc = CommonControl.Build(obs);
        var pair = Assert.Single(cc.Pairs);
        Assert.Equal(("a", "b", 2, "s2"), (pair.A, pair.B, pair.Count, pair.Signature));
        Assert.Equal("b", pair.Other("a"));
        Assert.Contains("hub", cc.Hubs);
        Assert.Empty(cc.Of("hub"));
        Assert.Single(cc.Of("b"));
    }
}

public class DevLedgerTests
{
    [Fact]
    public void Tells_launcher_fees_from_dev_buy_routing()
    {
        var launches = Enumerable.Range(0, 10).Select(i => Fixtures.Launch(i, ("feeWallet", 0.025))).ToList();
        var transfers = launches.Select(l => new Transfer("dev", "router", false, 2.0, "SOL", "transfer", l.Time.AddSeconds(-2), "r" + l.Mint))
            .Append(new Transfer("dev", "friend", false, 5.0, "SOL", "transfer", Fixtures.T0.AddDays(3), "x"))
            .ToList();

        var recipients = DevLedger.ClassifyRecipients(launches, transfers);

        var fee = Assert.Single(recipients, r => r.Address == "feeWallet");
        Assert.Equal(PaymentKind.LauncherFee, fee.Kind);
        Assert.Equal(10, fee.InCreateTx);
        var router = Assert.Single(recipients, r => r.Address == "router");
        Assert.Equal(PaymentKind.BuyRouting, router.Kind);
        Assert.Equal(10, router.NearLaunch);
        Assert.DoesNotContain(recipients, r => r.Address == "friend");
    }

    [Fact]
    public void No_launches_no_recipients() => Assert.Empty(DevLedger.ClassifyRecipients(new List<Launch>(), Array.Empty<Transfer>()));
}
