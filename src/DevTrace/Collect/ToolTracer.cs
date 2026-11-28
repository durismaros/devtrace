using System.Collections.Concurrent;
using DevTrace.Analysis;
using DevTrace.Helius;
using DevTrace.Solana;

namespace DevTrace.Collect;

/// <summary>Downloads the launcher's fee wallet and finds who pays it, who launches with it and where the fees go.</summary>
static class ToolTracer
{
    public static async Task<ToolTrace?> TraceAsync(HistoryFetcher fetcher, string feeWallet, int maxTx)
    {
        Log.Step($"Launcher fee wallet {Fmt.Short(feeWallet)}: who else pays it");
        var cache = await fetcher.FetchFullAsync(feeWallet, maxTx, "fee wallet");
        if (cache.Count == 0) return null;

        var payers = new ConcurrentDictionary<string, (int N, double Sol, int Launches, DateTimeOffset First, DateTimeOffset Last)>();
        var outflows = new ConcurrentBag<Transfer>();
        var fundings = new ConcurrentBag<(long Slot, int Index, Funding Funding)>();
        Parallel.ForEach(cache.Lines, raw =>
        {
            var tx = ParsedTx.Decode(raw);
            if (tx is null || tx.Failed) return;
            int launches = tx.InitializedMints.Count(m => m.Mint != Known.Wsol);
            foreach (var signer in tx.WalletSigners().Where(s => s != feeWallet))
            {
                double paid = tx.TopLevelPaymentsFrom(signer).Where(p => p.To == feeWallet).Sum(p => p.Sol);
                if (paid <= 0) continue;
                payers.AddOrUpdate(signer, (1, paid, launches, tx.Time, tx.Time),
                    (_, o) => (o.N + 1, o.Sol + paid, o.Launches + launches, tx.Time < o.First ? tx.Time : o.First, tx.Time > o.Last ? tx.Time : o.Last));
            }
            foreach (var t in Extract.Transfers(tx, feeWallet).Where(t => !t.Incoming && t.IsPlainTransfer)) outflows.Add(t);
            if (Extract.FirstFunding(new[] { tx }, feeWallet) is { } f) fundings.Add((tx.Slot, tx.Index, f));
        });

        var trace = new ToolTrace
        {
            FeeWallet = feeWallet,
            TxCount = cache.Count,
            Complete = cache.Meta.Complete,
            Payers = payers.Select(kv => new ToolPayer(kv.Key, kv.Value.N, kv.Value.Sol, kv.Value.Launches, kv.Value.First, kv.Value.Last))
                .OrderByDescending(p => p.Sol).ToList(),
            Outflows = outflows.OrderBy(t => t.Time).ToList(),
            Funding = cache.Meta.Complete ? fundings.OrderBy(f => f.Slot).ThenBy(f => f.Index).Select(f => f.Funding).FirstOrDefault() : null,
        };
        int dust = trace.Payers.Count(p => p.IsDust);
        Log.Info($"{trace.RealPayers.Count():N0} wallets paid the fee wallet ({dust:N0} dust/spam payers ignored); {trace.Launchers.Count():N0} launched tokens with it.");
        return trace;
    }

    /// <summary>
    /// Fee money that comes back to the dev: directly, or through a wallet that receives from the fee wallet
    /// and pays the dev. Either one means the dev (or its operator) owns the tool. Exchanges are not intermediaries:
    /// a fee wallet depositing to an exchange that the dev withdraws from proves nothing.
    /// </summary>
    public static List<FeeReturn> ReturnsToDev(ToolTrace trace, string dev, IEnumerable<Transfer> devTransfers, Func<string, bool> isExchange)
    {
        var fromFeeWallet = trace.Outflows.GroupBy(t => t.Counterparty).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));
        var result = new List<FeeReturn>();
        if (fromFeeWallet.TryGetValue(dev, out var direct)) result.Add(new FeeReturn(trace.FeeWallet, direct, direct));
        foreach (var g in devTransfers.Where(t => t.Incoming && t.IsPlainTransfer && t.Asset == "SOL" && t.Counterparty != trace.FeeWallet && !isExchange(t.Counterparty)).GroupBy(t => t.Counterparty))
            if (fromFeeWallet.TryGetValue(g.Key, out var outSol))
                result.Add(new FeeReturn(g.Key, outSol, g.Sum(t => t.Amount)));
        return result.OrderByDescending(r => r.ToDevSol).ToList();
    }
}
