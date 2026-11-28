namespace DevTrace.Util;

sealed record Dist(int N, double Mean, double Min, double P10, double P25, double P50, double P75, double P90, double Max, double Cv)
{
    public static readonly Dist Empty = new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
}

/// <summary>A value level that many observations sit on, e.g. "dev buy = 5.03 SOL in 41% of launches".</summary>
sealed record Level(double Center, int Count, double Share);

static class Stats
{
    public static double Percentile(IReadOnlyList<double> sorted, double q)
    {
        if (sorted.Count == 0) return double.NaN;
        double pos = (sorted.Count - 1) * q;
        int lo = (int)Math.Floor(pos), hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    public static Dist Of(IEnumerable<double> values)
    {
        var s = values.Where(v => !double.IsNaN(v) && !double.IsInfinity(v)).OrderBy(v => v).ToList();
        if (s.Count == 0) return Dist.Empty;
        double mean = s.Average();
        double sd = Math.Sqrt(s.Sum(v => (v - mean) * (v - mean)) / s.Count);
        return new Dist(s.Count, mean, s[0], Percentile(s, .1), Percentile(s, .25), Percentile(s, .5), Percentile(s, .75), Percentile(s, .9), s[^1],
            mean != 0 ? sd / Math.Abs(mean) : double.NaN);
    }

    public static double Median(IEnumerable<double> values) => Of(values).P50;

    /// <summary>Most common levels after rounding to <paramref name="step"/>; shows fixed amounts (e.g. 1.61 / 1.72 SOL buys).</summary>
    public static List<Level> Levels(IEnumerable<double> values, double step, int top = 6, double minShare = 0.03)
    {
        var list = values.Where(v => !double.IsNaN(v)).ToList();
        if (list.Count == 0) return new();
        return list.GroupBy(v => Math.Round(v / step))
            .Select(g => new Level(Median(g), g.Count(), g.Count() / (double)list.Count))
            .Where(l => l.Share >= minShare)
            .OrderByDescending(l => l.Count).Take(top).ToList();
    }

    public static double Share<T>(IReadOnlyCollection<T> items, Func<T, bool> predicate) =>
        items.Count == 0 ? double.NaN : items.Count(predicate) / (double)items.Count;

    public static List<(string Key, int Count, double Share)> Top(IEnumerable<string> keys, int top = 10)
    {
        var list = keys.ToList();
        return list.GroupBy(k => k).Select(g => (g.Key, g.Count(), g.Count() / (double)list.Count))
            .OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).Take(top).ToList();
    }
}
