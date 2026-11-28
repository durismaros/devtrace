using DevTrace.Solana;

namespace DevTrace.Analysis;

/// <summary>Turns decoded transactions into launches, legs, transfers and price observations.</summary>
static class Extract
{
    static readonly HashSet<string> TradingPrograms = new(Known.AmmPrograms)
    {
        Known.PumpFun, Known.PumpFees, "LanMV9sAd7wArD4vJFi2qDdfnVhFxYSUg6eADduJ3uj", "JUP6LkbZbjS1jKKwapdHNy74zcZ3tLUZoi5QNyVTaV4",
    };
    static readonly HashSet<string> PumpPrograms = new() { Known.PumpFun, Known.PumpSwap, Known.PumpFees };

    /// <summary>Token creations signed by <paramref name="dev"/> in this transaction.</summary>
    public static IEnumerable<Launch> Launches(ParsedTx tx, string dev)
    {
        if (tx.Failed || !tx.IsSigner(dev)) yield break;
        foreach (var (mint, parent) in tx.InitializedMints)
        {
            if (mint == Known.Wsol || Known.StableMints.Contains(mint)) continue;
            var pump = tx.PumpCreates.FirstOrDefault(c => c.Mint == mint);
            double fee = tx.FeePayer == dev ? tx.FeeLamports / 1e9 : 0;
            var payments = tx.TopLevelPaymentsFrom(dev).ToList();
            double rentKept = tx.SolMoves.Where(m => m.CreatesAccount && m.From == dev && tx.NativeDeltas.GetValueOrDefault(m.To) > 0).Sum(m => m.Sol);

            var launch = new Launch
            {
                Mint = mint,
                Signature = tx.Signature,
                Slot = tx.Slot,
                Index = tx.Index,
                Time = tx.Time,
                Launchpad = parent is Known.TokenProgram or Known.Token2022 ? "direct" : parent,
                CreateInstruction = pump?.Version ?? "",
                Name = pump?.Name,
                Symbol = pump?.Symbol,
                Uri = pump?.Uri,
                DevBuyTokens = tx.TokenDelta(dev, mint),
                DevSolChange = tx.SolDelta(dev),
                NetworkFeeSol = fee,
                PriorityFeeSol = tx.PriorityFeeSol,
                ComputeUnitLimit = tx.ComputeUnitLimit,
                ComputeUnitPrice = tx.ComputeUnitPriceMicroLamports,
                JitoTipSol = payments.Where(p => Known.JitoTips.Contains(p.To)).Sum(p => p.Sol),
                RentSol = rentKept,
                Payments = payments.Where(p => !Known.JitoTips.Contains(p.To)).Select(p => (p.To, p.Sol)).ToList(),
                CoSigners = tx.WalletSigners().Where(s => s != dev).ToList(),
                BundledInCreateTx = tx.HoldersChanged(mint).Where(h => h.Owner != dev && h.Delta > 0 && tx.IsSigner(h.Owner)).Select(h => h.Owner).ToList(),
                Programs = tx.TopPrograms.Where(p => !Known.Plumbing.Contains(p)).ToList(),
                OtherLegs = (tx.TokenDeltas.GetValueOrDefault(dev) ?? new()).Where(kv => kv.Key != mint && kv.Key != Known.Wsol).ToDictionary(kv => kv.Key, kv => kv.Value),
            };
            // Provisional; Investigation revalues it once quote prices are known.
            launch.DevBuySol = -launch.DevSolChange - fee - payments.Sum(p => p.Sol) - rentKept;
            yield return launch;
        }
    }

    /// <summary>Balance changes of tracked mints for signers (or only <paramref name="onlyWallet"/>) in this transaction.</summary>
    public static IEnumerable<Leg> Legs(ParsedTx tx, Func<string, bool> isTracked, string? onlyWallet = null)
    {
        if (tx.Failed) yield break;
        bool pure = !tx.Programs.Overlaps(TradingPrograms);
        bool onAmm = tx.LogInstructions.Contains("Migrate") || (tx.Programs.Contains(Known.PumpSwap) && !tx.Programs.Contains(Known.PumpFun));

        foreach (var (owner, deltas) in tx.TokenDeltas)
        {
            if (onlyWallet is not null && owner != onlyWallet) continue;
            bool signer = tx.IsSigner(owner);
            if (!signer && onlyWallet is null) continue; // pools and receivers are seen from the sender's side
            foreach (var (mint, delta) in deltas)
            {
                if (!isTracked(mint)) continue;
                string? counterparty = pure
                    ? tx.HoldersChanged(mint).Where(h => h.Owner != owner && Math.Sign(h.Delta) == -Math.Sign(delta)).OrderByDescending(h => Math.Abs(h.Delta)).Select(h => h.Owner).FirstOrDefault()
                    : null;
                yield return new Leg(
                    mint, owner, signer, delta, tx.SolDelta(owner), owner == tx.FeePayer ? tx.FeeLamports / 1e9 : 0,
                    deltas.Where(kv => kv.Key != mint && kv.Key != Known.Wsol).ToDictionary(kv => kv.Key, kv => kv.Value),
                    tx.TopLevelPaymentsFrom(owner).Select(p => (p.To, p.Sol)).ToList(),
                    tx.Signature, tx.Slot, tx.Index, tx.Time, pure, counterparty, onAmm);
            }
        }
    }

    /// <summary>SOL and stablecoin movements of <paramref name="wallet"/> that are not part of a swap.</summary>
    public static IEnumerable<Transfer> Transfers(ParsedTx tx, string wallet)
    {
        if (tx.Failed) yield break;
        var own = tx.TokenDeltas.GetValueOrDefault(wallet) ?? new();
        bool trades = own.Keys.Any(m => m != Known.Wsol && !Known.StableMints.Contains(m)) || (own.Keys.Any(Known.StableMints.Contains) && tx.Programs.Overlaps(TradingPrograms));

        if (trades)
        {
            foreach (var m in tx.TopLevelPaymentsFrom(wallet))
                yield return new Transfer(wallet, m.To, false, m.Sol, "SOL", Known.JitoTips.Contains(m.To) ? "jito-tip" : "trade-payment", tx.Time, tx.Signature);
            yield break;
        }

        bool pumpTx = tx.Programs.Overlaps(PumpPrograms);
        bool anyIncomingMove = false;
        foreach (var m in tx.SolMoves)
        {
            if (m.CreatesAccount || m.From == m.To) continue;
            if (m.From == wallet)
                yield return new Transfer(wallet, m.To, false, m.Sol, "SOL", Known.JitoTips.Contains(m.To) ? "jito-tip" : "transfer", tx.Time, tx.Signature);
            else if (m.To == wallet)
            {
                anyIncomingMove = true;
                yield return new Transfer(wallet, m.From, true, m.Sol, "SOL", pumpTx ? "creator-fee" : "transfer", tx.Time, tx.Signature);
            }
        }

        // Creator fees paid out by direct lamport changes (no System transfer instruction).
        double fee = tx.FeePayer == wallet ? tx.FeeLamports / 1e9 : 0;
        double gain = tx.SolDelta(wallet) + fee;
        if (pumpTx && !anyIncomingMove && gain > 0.0001)
            yield return new Transfer(wallet, "pump.fun creator vault", true, gain, "SOL", "creator-fee", tx.Time, tx.Signature);

        foreach (var (mint, delta) in own.Where(kv => Known.StableMints.Contains(kv.Key)))
        {
            var cp = tx.HoldersChanged(mint).Where(h => h.Owner != wallet && Math.Sign(h.Delta) == -Math.Sign(delta)).OrderByDescending(h => Math.Abs(h.Delta)).Select(h => h.Owner).FirstOrDefault();
            yield return new Transfer(wallet, cp ?? "?", delta > 0, Math.Abs(delta), "USD", "transfer", tx.Time, tx.Signature);
        }
    }

    /// <summary>Exchange rates of non-tracked mints against SOL from simple two-leg swaps.</summary>
    public static IEnumerable<PricePoint> PricePoints(ParsedTx tx, Func<string, bool> isTracked)
    {
        if (tx.Failed) yield break;
        foreach (var owner in tx.Signers)
        {
            if (!tx.TokenDeltas.TryGetValue(owner, out var deltas)) continue;
            var tokens = deltas.Where(kv => kv.Key != Known.Wsol).ToList();
            if (tokens.Count != 1 || isTracked(tokens[0].Key)) continue;
            double sol = tx.SolDelta(owner) + (owner == tx.FeePayer ? tx.FeeLamports / 1e9 : 0) + tx.TopLevelPaymentsFrom(owner).Sum(p => p.Sol);
            var (mint, amount) = tokens[0];
            if (Math.Abs(sol) < 0.005 || Math.Sign(sol) == Math.Sign(amount) || amount == 0) continue;
            yield return new PricePoint(mint, tx.Time.ToUnixTimeSeconds(), Math.Abs(sol / amount));
        }
    }

    /// <summary>Pairs of wallets that signed the same transaction (common control).</summary>
    public static IEnumerable<CoSignObs> CoSigners(ParsedTx tx)
    {
        if (tx.Failed) yield break;
        var signers = tx.WalletSigners().Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        for (int i = 0; i < signers.Count; i++)
            for (int j = i + 1; j < signers.Count; j++)
                yield return new CoSignObs(signers[i], signers[j], tx.Signature, tx.Time);
    }

    /// <summary>First incoming SOL transfer of a wallet among its earliest transactions.</summary>
    public static Funding? FirstFunding(IEnumerable<ParsedTx> earliestFirst, string wallet)
    {
        foreach (var tx in earliestFirst)
        {
            if (tx.Failed) continue;
            var m = tx.SolMoves.Where(x => x.To == wallet && x.From != wallet && x.Lamports >= 1_000_000).OrderByDescending(x => x.Lamports).FirstOrDefault();
            if (m is not null) return new Funding(wallet, m.From, m.Sol, tx.HasTime ? tx.Time : null, tx.Signature);
        }
        return null;
    }
}
