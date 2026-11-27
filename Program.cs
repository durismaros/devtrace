using System.Globalization;
using DevTrace;
using DevTrace.Analysis;
using DevTrace.Helius;
using DevTrace.Report;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

Options? opt;
try { opt = Options.Parse(args); }
catch (Exception ex) when (ex is ArgumentException or FormatException) { Console.Error.WriteLine(ex.Message); opt = null; }
if (opt is null)
{
    Options.PrintUsage();
    return 1;
}

HeliusClient? client = null;
if (opt.Online)
{
    if (opt.ApiKey is null)
    {
        Log.Error("Missing Helius API key. Set HELIUS_API_KEY or pass --key <KEY> (free key: https://dashboard.helius.dev).");
        return 1;
    }
    client = new HeliusClient(opt.ApiKey, opt.Rps);
}

try
{
    using (client)
    {
        var inv = new Investigation(opt, client);
        await inv.RunAsync();

        Log.Step("Writing report");
        var outDir = Path.Combine(opt.DataDir, opt.Dev);
        Directory.CreateDirectory(outDir);
        var reportPath = Path.Combine(outDir, "report.md");
        File.WriteAllText(reportPath, new ReportWriter(inv).Build());
        CsvExport.WriteAll(inv, outDir);
        var cluster = new HashSet<string>(inv.Wallets.Values.Where(w => w.IsCluster).Select(w => w.Address)) { inv.Dev };
        File.WriteAllText(Path.Combine(outDir, "graph.dot"), Graph.Dot(inv, cluster));

        Console.WriteLine();
        int Count(Role r) => inv.Wallets.Values.Count(w => w.Role == r);
        Log.Info($"Launches: {inv.AllLaunches.Count:N0} (analysed {inv.Analyzed.Count:N0}) | bundlers {Count(Role.Bundler)}, support {Count(Role.Support)}, " +
                 $"operators {Count(Role.Operator)}, likely {Count(Role.LikelyOperator)} | recurring bots {Count(Role.RecurringBot)} | dev result {Fmt.SSol(inv.Economics.Total)}");
        if (client is not null) Log.Info($"Helius: {client.Calls:N0} requests, ~{client.Credits:N0} credits.");
        Log.Info($"Report: {Path.GetFullPath(reportPath)}");
        Log.Info($"CSVs and graph.dot: {Path.GetFullPath(outDir)}");
    }
    return 0;
}
catch (Exception ex)
{
    Log.Error(ex.Message);
    if (Environment.GetEnvironmentVariable("DEVTRACE_DEBUG") == "1") Console.Error.WriteLine(ex);
    return 1;
}
