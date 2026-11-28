namespace DevTrace.Report;

sealed partial class ReportWriter
{
    void Tool()
    {
        md.H2("8. The launcher tool");
        if (inv.ToolFeeRecipients.Count == 0)
        {
            md.P("No small recurring payment in the creation transactions, so no launcher fee wallet was identified (the dev may run its own code or a tool without per-launch fees).");
            return;
        }
        md.P($"Fee wallet(s): {string.Join(", ", inv.ToolFeeRecipients.Select(Name))}. A fixed payment in every launch is how a launcher tool charges its users.");
        if (inv.Tool is not { } t) { md.P("_Fee wallet not traced (--no-tool-trace)._"); return; }

        var launchers = t.Launchers.ToList();
        int dust = t.Payers.Count(p => p.IsDust);
        md.Bullet($"Traced {Name(t.FeeWallet)}: {t.TxCount:N0} transactions{(t.Complete ? " (complete history)" : $" (capped at --tool-max-tx {inv.Options.ToolMaxTx:N0})")}.");
        md.Bullet($"{t.RealPayers.Count():N0} wallets paid it ({dust:N0} more sent only dust, i.e. spam, and are ignored); **{launchers.Count:N0} launched tokens** in the same transactions. " +
                  $"The 5 biggest launchers made {Fmt.Pct(t.TopFiveShare)} of all launches through it.");
        md.Bullet(ToolVerdict(t));
        if (t.Funding is { Funder: { } funder } f) md.Bullet($"Fee wallet first funded by {Name(funder)} ({f.Sol:0.###} SOL, {Fmt.Time(f.Time)}): likely the tool's author.");
        foreach (var r in t.ReturnsToDev)
            md.Bullet(r.Via == t.FeeWallet
                ? $"**The fee wallet pays the dev directly**: {Fmt.Sol(r.ToDevSol)}. The dev (or its operator) owns the tool."
                : $"**Fees come back to the dev**: the fee wallet sent {Fmt.Sol(r.FromFeeWalletSol)} to {Name(r.Via)}, which paid the dev {Fmt.Sol(r.ToDevSol)}.");

        md.Table(new[] { "Wallet", " Launches", " Payments", " Fees paid", "First", "Last", "Role here" },
            t.RealPayers.OrderByDescending(p => p.Launches).ThenByDescending(p => p.Sol).Take(25).Select(p => new[]
            {
                Name(p.Wallet), $"{p.Launches:N0}", $"{p.Payments:N0}", $"{p.Sol:0.###}", Fmt.Date(p.First), Fmt.Date(p.Last),
                p.Wallet == t.Funding?.Funder ? "funded the fee wallet" : RoleOf(p.Wallet),
            }));
        var outs = t.Outflows.GroupBy(x => x.Counterparty).OrderByDescending(g => g.Sum(x => x.Amount)).Take(8).ToList();
        if (outs.Count > 0)
            md.Table(new[] { "Fees sent to", "Role", " Count", " SOL" }, outs.Select(g => new[] { Name(g.Key), RoleOf(g.Key), $"{g.Count()}", $"{g.Sum(x => x.Amount):#,0.###}" }));
    }

    string ToolVerdict(ToolTrace t)
    {
        int others = t.Launchers.Count(p => p.Wallet != inv.Dev);
        return t.IsPrivate
            ? $"Verdict: a **private tool**. {others} other launching wallet(s), and the top 5 make {Fmt.Pct(t.TopFiveShare)} of launches: most likely the same operator's other or earlier dev wallets."
            : $"Verdict: a **shared/commercial launcher** with {t.Launchers.Count():N0} launching wallets; its payers are customers, not necessarily the same operator.";
    }
}
