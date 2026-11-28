using System.Text;
using System.Text.Json.Nodes;
using DevTrace.Analysis;
using DevTrace.Solana;

namespace DevTrace.Tests;

/// <summary>Builds jsonParsed transactions like the ones getTransactionsForAddress returns.</summary>
static class TxBuilder
{
    public static readonly string Dev = Key(1), Mint = Key(2), Curve = Key(3), Fee = Key(4), Other = Key(5);

    public static string Key(byte seed)
    {
        var b = new byte[32];
        b[0] = seed;
        b[31] = (byte)(seed * 7 + 1);
        return Base58.Encode(b);
    }

    public static byte[] PumpCreateData(string name, string symbol, string uri, string creator)
    {
        var data = new List<byte> { 214, 144, 76, 236, 95, 139, 49, 180 }; // create_v2
        foreach (var s in new[] { name, symbol, uri })
        {
            var e = Encoding.UTF8.GetBytes(s);
            data.AddRange(BitConverter.GetBytes(e.Length));
            data.AddRange(e);
        }
        data.AddRange(Base58.Decode(creator)!);
        return data.ToArray();
    }

    /// <summary>A pump.fun create_v2 by <see cref="Dev"/>: 0.025 SOL launcher fee, 0.02 SOL rent for the curve, a 1 SOL dev buy.</summary>
    public static string Create(long slot = 1000, long blockTime = 1761354000)
    {
        var keys = new[] { Dev, Mint, Curve, Fee, Known.SystemProgram, Known.PumpFun, Known.Token2022, Known.ComputeBudget };
        long[] pre = { 10_000_000_000, 0, 0, 5_000_000_000, 1, 1, 1, 1 };
        long[] post = (long[])pre.Clone();
        post[0] -= 1_000_000_000 + 25_000_000 + 20_000_000 + 10_000; // dev buy + fee + rent + network fee
        post[2] += 1_000_000_000 + 20_000_000;
        post[3] += 25_000_000;
        var cuLimit = new byte[] { 2 }.Concat(BitConverter.GetBytes(250_000u)).ToArray();
        var cuPrice = new byte[] { 3 }.Concat(BitConverter.GetBytes(1_500_000ul)).ToArray();

        var tx = new JsonObject
        {
            ["slot"] = slot,
            ["transactionIndex"] = 7,
            ["blockTime"] = blockTime,
            ["transaction"] = new JsonObject
            {
                ["signatures"] = new JsonArray("sig-create-" + slot),
                ["message"] = new JsonObject
                {
                    ["accountKeys"] = new JsonArray(keys.Select((k, i) => (JsonNode)new JsonObject { ["pubkey"] = k, ["signer"] = i <= 1, ["writable"] = true }).ToArray()),
                    ["instructions"] = new JsonArray(
                        new JsonObject { ["programId"] = Known.ComputeBudget, ["accounts"] = new JsonArray(), ["data"] = Base58.Encode(cuLimit) },
                        new JsonObject { ["programId"] = Known.ComputeBudget, ["accounts"] = new JsonArray(), ["data"] = Base58.Encode(cuPrice) },
                        new JsonObject
                        {
                            ["programId"] = Known.PumpFun,
                            ["accounts"] = new JsonArray(Mint, Curve, Dev),
                            ["data"] = Base58.Encode(PumpCreateData("Doge Mars", "DOGE", "https://ipfs.io/ipfs/QmX", Dev)),
                        },
                        SystemTransfer(Dev, Fee, 25_000_000)),
                },
            },
            ["meta"] = new JsonObject
            {
                ["err"] = null,
                ["fee"] = 10_000,
                ["preBalances"] = new JsonArray(pre.Select(v => (JsonNode)v).ToArray()),
                ["postBalances"] = new JsonArray(post.Select(v => (JsonNode)v).ToArray()),
                ["preTokenBalances"] = new JsonArray(),
                ["postTokenBalances"] = new JsonArray(TokenBalance(Dev, Mint, 30_000_000_000_000, 6)),
                ["innerInstructions"] = new JsonArray(new JsonObject
                {
                    ["index"] = 2,
                    ["instructions"] = new JsonArray(
                        new JsonObject { ["program"] = "spl-token", ["programId"] = Known.Token2022, ["parsed"] = new JsonObject { ["type"] = "initializeMint2", ["info"] = new JsonObject { ["mint"] = Mint, ["decimals"] = 6 } } },
                        new JsonObject { ["program"] = "system", ["programId"] = Known.SystemProgram, ["parsed"] = new JsonObject { ["type"] = "createAccount", ["info"] = new JsonObject { ["source"] = Dev, ["newAccount"] = Curve, ["lamports"] = 20_000_000 } } }),
                }),
                ["logMessages"] = new JsonArray("Program log: Instruction: CreateV2"),
            },
        };
        return tx.ToJsonString();
    }

    public static JsonObject SystemTransfer(string from, string to, long lamports) => new()
    {
        ["program"] = "system",
        ["programId"] = Known.SystemProgram,
        ["parsed"] = new JsonObject { ["type"] = "transfer", ["info"] = new JsonObject { ["source"] = from, ["destination"] = to, ["lamports"] = lamports } },
    };

    public static JsonObject TokenBalance(string owner, string mint, long raw, int decimals) => new()
    {
        ["accountIndex"] = 100,
        ["mint"] = mint,
        ["owner"] = owner,
        ["uiTokenAmount"] = new JsonObject { ["amount"] = raw.ToString(), ["decimals"] = decimals },
    };
}

public class PumpFunTests
{
    [Fact]
    public void Decodes_create_v2()
    {
        var data = TxBuilder.PumpCreateData("Doge Mars", "DOGE", "https://ipfs.io/ipfs/QmX", TxBuilder.Dev);
        var c = PumpFun.TryDecodeCreate(data, new[] { TxBuilder.Mint })!;
        Assert.Equal(TxBuilder.Mint, c.Mint);
        Assert.Equal("Doge Mars", c.Name);
        Assert.Equal("DOGE", c.Symbol);
        Assert.Equal("https://ipfs.io/ipfs/QmX", c.Uri);
        Assert.Equal(TxBuilder.Dev, c.Creator);
        Assert.Equal("create_v2", c.Version);
    }

    [Fact]
    public void Ignores_other_instructions_and_truncated_data()
    {
        var data = TxBuilder.PumpCreateData("Doge", "D", "u", TxBuilder.Dev);
        Assert.Null(PumpFun.TryDecodeCreate(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, new[] { TxBuilder.Mint }));
        Assert.Null(PumpFun.TryDecodeCreate(data[..14], new[] { TxBuilder.Mint }));
        Assert.Null(PumpFun.TryDecodeCreate(data, Array.Empty<string>()));
    }
}

public class ParsedTxTests
{
    [Fact]
    public void Decodes_balances_instructions_and_compute_budget()
    {
        var tx = ParsedTx.Decode(TxBuilder.Create())!;
        Assert.Equal("sig-create-1000", tx.Signature);
        Assert.Equal(1000, tx.Slot);
        Assert.Equal(7, tx.Index);
        Assert.True(tx.HasTime);
        Assert.False(tx.Failed);
        Assert.Equal(TxBuilder.Dev, tx.FeePayer);
        Assert.Equal(new[] { TxBuilder.Dev, TxBuilder.Mint }, tx.Signers);
        // The new mint signs too, but it is a keypair created in this transaction, not a wallet.
        Assert.Equal(new[] { TxBuilder.Dev }, tx.WalletSigners());
        Assert.Equal(250_000, tx.ComputeUnitLimit);
        Assert.Equal(1_500_000, tx.ComputeUnitPriceMicroLamports);
        Assert.Equal(0.000375, tx.PriorityFeeSol, 9);
        Assert.Equal(-1.04501, tx.SolDelta(TxBuilder.Dev), 9);
        Assert.Equal(30_000_000, tx.TokenDelta(TxBuilder.Dev, TxBuilder.Mint), 6);
        Assert.Contains((TxBuilder.Mint, Known.PumpFun), tx.InitializedMints);
        Assert.Single(tx.PumpCreates);
        Assert.Contains("CreateV2", tx.LogInstructions);
        var payment = Assert.Single(tx.TopLevelPaymentsFrom(TxBuilder.Dev));
        Assert.Equal(TxBuilder.Fee, payment.To);
        Assert.Equal(0.025, payment.Sol, 9);
    }

    [Fact]
    public void Extracts_the_launch_with_its_costs()
    {
        var tx = ParsedTx.Decode(TxBuilder.Create())!;
        var launch = Assert.Single(Extract.Launches(tx, TxBuilder.Dev));
        Assert.Equal(TxBuilder.Mint, launch.Mint);
        Assert.Equal(Known.PumpFun, launch.Launchpad);
        Assert.Equal("create_v2", launch.CreateInstruction);
        Assert.Equal("Doge Mars", launch.Name);
        Assert.Equal("DOGE", launch.Symbol);
        Assert.Equal(0.00001, launch.NetworkFeeSol, 9);
        Assert.Equal(0.02, launch.RentSol, 9);
        Assert.Equal(TxBuilder.Fee, Assert.Single(launch.Payments).To);
        // SOL out (1.04501) minus network fee, launcher fee and rent = the dev buy.
        Assert.Equal(1.0, launch.DevBuySol, 9);
        Assert.Empty(Extract.Launches(tx, TxBuilder.Other));
    }

    [Fact]
    public void Failed_transactions_produce_nothing()
    {
        var json = JsonNode.Parse(TxBuilder.Create())!;
        json["meta"]!["err"] = new JsonObject { ["InstructionError"] = new JsonArray(0, "Custom") };
        var tx = ParsedTx.Decode(json.ToJsonString())!;
        Assert.True(tx.Failed);
        Assert.Empty(Extract.Launches(tx, TxBuilder.Dev));
        Assert.Empty(Extract.Legs(tx, _ => true));
        Assert.Empty(Extract.Transfers(tx, TxBuilder.Dev));
    }

    [Fact]
    public void Missing_block_time_is_flagged()
    {
        var tx = ParsedTx.Decode(TxBuilder.Create(blockTime: 0))!;
        Assert.False(tx.HasTime);
        Assert.Null(Extract.FirstFunding(new[] { tx }, TxBuilder.Curve)!.Time);
    }

    [Fact]
    public void Plain_transfer_is_a_transfer_for_both_sides()
    {
        var raw = """
        {"slot":5,"transactionIndex":1,"blockTime":1761354000,
         "transaction":{"signatures":["s1"],"message":{"accountKeys":[{"pubkey":"DEV","signer":true},{"pubkey":"OTHER","signer":false},{"pubkey":"SYS","signer":false}],
           "instructions":[{"program":"system","programId":"SYS","parsed":{"type":"transfer","info":{"source":"DEV","destination":"OTHER","lamports":2000000000}}}]}},
         "meta":{"err":null,"fee":5000,"preBalances":[5000000000,0,1],"postBalances":[2999995000,2000000000,1],"preTokenBalances":[],"postTokenBalances":[],"innerInstructions":[],"logMessages":[]}}
        """.Replace("DEV", TxBuilder.Dev).Replace("OTHER", TxBuilder.Other).Replace("SYS", Known.SystemProgram);
        var tx = ParsedTx.Decode(raw)!;
        var sent = Assert.Single(Extract.Transfers(tx, TxBuilder.Dev));
        Assert.False(sent.Incoming);
        Assert.Equal(2.0, sent.Amount, 9);
        Assert.Equal("transfer", sent.Kind);
        var received = Assert.Single(Extract.Transfers(tx, TxBuilder.Other));
        Assert.True(received.Incoming);
        Assert.Equal(TxBuilder.Dev, received.Counterparty);
        var funding = Extract.FirstFunding(new[] { tx }, TxBuilder.Other)!;
        Assert.Equal(TxBuilder.Dev, funding.Funder);
        Assert.Equal(2.0, funding.Sol, 9);
    }
}
