using DevTrace.Analysis;

namespace DevTrace.Report;

/// <summary>Writes every output of an investigation: report.md, summary.json, the CSV tables and graph.dot.</summary>
static class OutputWriter
{
    /// <returns>The path of report.md.</returns>
    public static string WriteAll(Investigation inv, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var now = DateTimeOffset.UtcNow;

        var reportPath = Path.Combine(outDir, "report.md");
        Files.WriteAllTextAtomic(reportPath, new ReportWriter(inv, now).Build());
        Files.WriteAllTextAtomic(Path.Combine(outDir, "summary.json"), JsonSummary.Build(inv, now));
        CsvExport.WriteAll(inv, outDir);

        var cluster = new HashSet<string>(inv.Wallets.Values.Where(w => w.IsCluster).Select(w => w.Address)) { inv.Dev };
        Files.WriteAllTextAtomic(Path.Combine(outDir, "graph.dot"), Graph.Dot(inv, cluster));
        return reportPath;
    }
}
