using DevTrace.Solana;

namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Coverage()
    {
        md.H2("10. Data coverage and limits");
        var h = inv.DevHistory;
        md.Bullet($"Dev history: {h.TxCount:N0} transactions, {(h.Complete ? "complete" : "partial")}.");
        md.Bullet($"Tokens: {inv.AllLaunches.Count:N0} created, {_launches.Count:N0} analysed with up to {inv.Options.TokenTx} transactions each " +
                  $"({_launches.Sum(l => l.Market!.TxCount):N0} transactions, {_launches.Sum(l => l.Market!.Trades.Count):N0} trades); {_launches.Count(l => l.Market!.WindowComplete):N0} windows cover the whole token life.");
        md.Bullet($"Wallet profiles: {inv.Wallets.Count:N0}; first funders looked up: {inv.Funding.Fundings.Count:N0}; relays resolved: {inv.Sources.Values.Count(s => s.ViaRelay)}; full cluster histories: {inv.DeepHistories.Count}.");
        md.Bullet($"Co-signature pairs: {inv.CoSigns.Pairs.Count:N0} ({inv.CoSigns.Hubs.Count} hub signers ignored).");
        var quotes = inv.Pricing.Quotes.Where(q => !Known.StableMints.Contains(q)).ToList();
        if (quotes.Count > 0)
            md.Bullet($"Quote tokens valued in SOL: {string.Join(", ", quotes.Select(q => $"{inv.Pricing.Symbol(q)} ({inv.Pricing.ObservedPoints(q):N0} observed swaps{(inv.Pricing.HasFallback(q) ? ", current price fallback" : "")})"))}. Without observed swaps, historical values use today's price.");
        md.Bullet(inv.Labels.IdentityAvailable
            ? "Exchange/entity labels: built-in list, your labels.csv and the Helius Wallet Identity API."
            : "Exchange/entity labels: built-in list and your labels.csv (the Helius Wallet Identity API needs a paid plan). A shared source may be an exchange hot wallet: check it on Solscan and add it to labels.csv.");
        if (inv.Client is not null) md.Bullet($"Helius usage this run: {inv.Client.Calls:N0} requests, ~{inv.Client.Credits:N0} credits.");
        md.Bullet("Off-chain signals (Telegram groups, private tool settings, KOL deals) are not visible on-chain. Roles are inferred from the evidence listed per wallet; treat \"likely operator\" as a lead, not proof.");
    }
}
