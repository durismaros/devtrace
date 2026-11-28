namespace DevTrace.Analysis;

/// <summary>
/// Common control from co-signatures: a transaction signed by two wallets was signed by someone holding both keys.
/// Signers that co-sign with many unrelated wallets (relayers, bot fee payers) are hubs and prove nothing.
/// </summary>
sealed class CommonControl
{
    /// <summary>A signer co-signing with more distinct wallets than this is a service, not an owner.</summary>
    public const int HubPartners = 20;

    public List<CoSign> Pairs { get; private init; } = new();
    public HashSet<string> Hubs { get; private init; } = new();
    readonly Dictionary<string, List<CoSign>> _byWallet = new();

    public IReadOnlyList<CoSign> Of(string wallet) => _byWallet.TryGetValue(wallet, out var l) ? l : Array.Empty<CoSign>();

    public static CommonControl Build(IEnumerable<CoSignObs> observations)
    {
        var unique = observations.DistinctBy(o => (o.A, o.B, o.Signature)).ToList();
        var partners = new Dictionary<string, HashSet<string>>();
        foreach (var o in unique)
        {
            Partner(partners, o.A, o.B);
            Partner(partners, o.B, o.A);
        }
        var hubs = partners.Where(kv => kv.Value.Count > HubPartners).Select(kv => kv.Key).ToHashSet();

        var pairs = unique.Where(o => !hubs.Contains(o.A) && !hubs.Contains(o.B))
            .GroupBy(o => (o.A, o.B))
            .Select(g =>
            {
                var first = g.MinBy(o => o.Time)!;
                return new CoSign(g.Key.A, g.Key.B, g.Count(), first.Signature, first.Time);
            })
            .OrderByDescending(p => p.Count).ToList();

        var cc = new CommonControl { Pairs = pairs, Hubs = hubs };
        foreach (var p in pairs)
        {
            cc.Index(p.A, p);
            cc.Index(p.B, p);
        }
        return cc;
    }

    void Index(string wallet, CoSign pair)
    {
        if (!_byWallet.TryGetValue(wallet, out var list)) _byWallet[wallet] = list = new();
        list.Add(pair);
    }

    static void Partner(Dictionary<string, HashSet<string>> map, string a, string b)
    {
        if (!map.TryGetValue(a, out var set)) map[a] = set = new();
        set.Add(b);
    }
}
