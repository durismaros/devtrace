using System.Globalization;
using DevTrace;
using DevTrace.Analysis;
using DevTrace.Helius;
using DevTrace.Report;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

Options opt;
try
{
    opt = Options.Parse(args, Environment.GetEnvironmentVariable("HELIUS_API_KEY"));
}
catch (UsageException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    Console.Error.WriteLine("Run with --help for usage.");
    return 2;
}

switch (opt.Command)
{
    case Command.Help:
        Options.PrintUsage();
        return 0;
    case Command.Version:
        Console.WriteLine($"DevTrace {Options.Version}");
        return 0;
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

// Everything downloaded is already on disk page by page, so an interrupted run loses nothing.
Console.CancelKeyPress += (_, _) => Log.Warn("Interrupted. Downloaded data is cached: run the same command again to resume.");

try
{
    using (client)
    {
        var inv = new Investigation(opt, client);
        await inv.RunAsync();

        Log.Step("Writing report");
        var reportPath = OutputWriter.WriteAll(inv, opt.OutputDir);

        Console.WriteLine();
        int Count(Role r) => inv.Wallets.Values.Count(w => w.Role == r);
        Log.Info($"Launches: {inv.AllLaunches.Count:N0} (analysed {inv.Analyzed.Count:N0}) | bundlers {Count(Role.Bundler)}, support {Count(Role.Support)}, " +
                 $"operators {Count(Role.Operator)}, likely {Count(Role.LikelyOperator)} | recurring bots {Count(Role.RecurringBot)} | dev result {Fmt.SSol(inv.Economics.Total)}");
        if (client is not null) Log.Info($"Helius: {client.Calls:N0} requests, ~{client.Credits:N0} credits.");
        Log.Info($"Report: {Path.GetFullPath(reportPath)}");
        Log.Info($"summary.json, CSVs and graph.dot: {Path.GetFullPath(opt.OutputDir)}");
    }
    return 0;
}
catch (Exception ex)
{
    Log.Error(ex.Message);
    if (Environment.GetEnvironmentVariable("DEVTRACE_DEBUG") == "1") Console.Error.WriteLine(ex);
    else Console.Error.WriteLine("Run with DEVTRACE_DEBUG=1 for details.");
    return 1;
}
