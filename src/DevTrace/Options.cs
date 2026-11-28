using System.Globalization;
using System.Reflection;

namespace DevTrace;

/// <summary>Invalid command line; the message says what is wrong.</summary>
sealed class UsageException(string message) : Exception(message);

enum Command { Run, Report, Help, Version }

/// <summary>Command-line options. See <see cref="PrintUsage"/> and the README for their meaning.</summary>
sealed class Options
{
    public Command Command { get; private set; } = Command.Run;
    public string Dev { get; private set; } = "";
    public string? ApiKey { get; private set; }
    public string DataDir { get; private set; } = "data";
    /// <summary>Where report.md and the CSVs go; defaults to &lt;data&gt;/&lt;dev&gt;.</summary>
    public string? OutDir { get; private set; }
    public int MaxTx { get; private set; } = 150_000;
    public int MaxTokens { get; private set; }
    public int TokenTx { get; private set; } = 300;
    public int Deep { get; private set; } = 3;
    public int MaxFunding { get; private set; } = 80;
    public int FundingDepth { get; private set; } = 2;
    public bool OffChain { get; private set; } = true;
    public bool Identity { get; private set; } = true;
    public bool TraceTool { get; private set; } = true;
    public int ToolMaxTx { get; private set; } = 30_000;
    public double Rps { get; private set; } = 8;
    public int Concurrency { get; private set; } = 4;
    public double? SolUsd { get; private set; }
    public string? LabelsFile { get; private set; }
    public Dictionary<string, double> QuotePrices { get; } = new();

    /// <summary>Fewer transactions per token than this cannot show a launch's first trades.</summary>
    public const int MinTokenTx = 20;

    public bool Online => Command == Command.Run;
    public string OutputDir => OutDir ?? Path.Combine(DataDir, Dev);

    public static string Version =>
        (typeof(Options).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    /// <summary>Parses the command line. Throws <see cref="UsageException"/> with a readable message on bad input.</summary>
    public static Options Parse(IReadOnlyList<string> args, string? apiKeyFromEnv = null)
    {
        var o = new Options { ApiKey = apiKeyFromEnv };
        var positional = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            string? inline = null;
            if (a.StartsWith("--", StringComparison.Ordinal) && a.IndexOf('=') is var eq and > 2)
            {
                inline = a[(eq + 1)..];
                a = a[..eq];
            }

            string Next()
            {
                if (inline is not null) return inline;
                if (i + 1 >= args.Count) throw new UsageException($"{a} needs a value.");
                return args[++i];
            }
            int Int(int min)
            {
                var v = Next();
                if (!int.TryParse(v.Replace("_", "").Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    throw new UsageException($"{a} expects a whole number, got '{v}'.");
                if (n < min) throw new UsageException($"{a} must be at least {min}, got {n}.");
                return n;
            }
            double Positive()
            {
                var v = Next();
                if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d))
                    throw new UsageException($"{a} expects a number, got '{v}'.");
                if (d <= 0) throw new UsageException($"{a} must be greater than 0, got {v}.");
                return d;
            }
            void Flag()
            {
                if (inline is not null) throw new UsageException($"{a} does not take a value.");
            }

            switch (a)
            {
                case "--key": o.ApiKey = Next(); break;
                case "--data": o.DataDir = Next(); break;
                case "--out": o.OutDir = Next(); break;
                case "--max-tx": o.MaxTx = Int(1); break;
                case "--max-tokens": o.MaxTokens = Int(0); break;
                case "--token-tx": o.TokenTx = Math.Max(MinTokenTx, Int(1)); break;
                case "--deep": o.Deep = Int(0); break;
                case "--max-funding": o.MaxFunding = Int(0); break;
                case "--funding-depth": o.FundingDepth = Int(0); break;
                case "--no-offchain": Flag(); o.OffChain = false; break;
                case "--no-identity": Flag(); o.Identity = false; break;
                case "--no-tool-trace": Flag(); o.TraceTool = false; break;
                case "--tool-max-tx": o.ToolMaxTx = Int(1); break;
                case "--rps": o.Rps = Positive(); break;
                case "--concurrency": o.Concurrency = Int(1); break;
                case "--sol-usd": o.SolUsd = Positive(); break;
                case "--labels": o.LabelsFile = Next(); break;
                case "--quote-price":
                    var kv = Next().Split('=', 2);
                    if (kv.Length != 2 || !SolanaAddress.IsValid(kv[0].Trim()))
                        throw new UsageException("--quote-price expects <MINT>=<SOL per token>, e.g. --quote-price <MINT>=0.00004");
                    if (!double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) || !double.IsFinite(px) || px <= 0)
                        throw new UsageException($"--quote-price: '{kv[1]}' is not a positive SOL price.");
                    o.QuotePrices[kv[0].Trim()] = px;
                    break;
                case "-h" or "--help" or "help":
                    o.Command = Command.Help;
                    return o;
                case "-V" or "--version" or "version":
                    o.Command = Command.Version;
                    return o;
                default:
                    if (a.StartsWith('-')) throw new UsageException($"Unknown option {a}.");
                    positional.Add(a);
                    break;
            }
        }

        switch (positional.Count)
        {
            case 0:
                throw new UsageException("Missing the dev wallet address.");
            case 1:
                o.Dev = positional[0];
                break;
            case 2 when positional[0] is "run" or "report":
                o.Command = positional[0] == "run" ? Command.Run : Command.Report;
                o.Dev = positional[1];
                break;
            case 2:
                throw new UsageException($"Unknown command '{positional[0]}' (expected 'run' or 'report').");
            default:
                throw new UsageException($"Too many arguments: {string.Join(" ", positional)}.");
        }

        o.Dev = o.Dev.Trim();
        if (!SolanaAddress.IsValid(o.Dev)) throw new UsageException($"'{o.Dev}' is not a valid Solana address.");
        if (string.IsNullOrWhiteSpace(o.ApiKey)) o.ApiKey = null;
        return o;
    }

    public static void PrintUsage() => Console.WriteLine($"""
        DevTrace {Version}: investigates a token-launching wallet (dev), every token it created, every early buyer,
        the bundler/operator cluster and how the wallets are funded and linked.

        Usage:
          DevTrace [run|report] <DEV_WALLET> [options]
          dotnet run -c Release --project src/DevTrace -- [run|report] <DEV_WALLET> [options]

        Commands:
          run      Download what is missing (cached, resumable), then write the report (default)
          report   Only rebuild the report from cached data (no API calls)

        Options:
          --key <KEY>              Helius API key (or env HELIUS_API_KEY)
          --max-tokens <N>         Analyse only the N most recent launches (default: all)
          --token-tx <N>           Transactions downloaded per token, from its creation (default 300, min {MinTokenTx})
          --deep <N>               Full histories of the N biggest cluster wallets (default 3)
          --max-funding <N>        Wallets whose first funder is looked up (default 80)
          --funding-depth <N>      Funder-of-funder levels for the cluster (default 2)
          --max-tx <N>             Cap for a single wallet's history (default 150000)
          --tool-max-tx <N>        Cap for the launcher fee wallet trace (default 30000)
          --no-tool-trace          Skip tracing the launcher fee wallet (other dev wallets using it)
          --no-offchain            Skip downloading token metadata JSON (socials, description)
          --no-identity            Skip Helius Wallet Identity labels (paid plans only)
          --labels <FILE>          CSV "address,label" with your own labels (default <data>/labels.csv)
          --quote-price MINT=X     Fallback SOL price for a quote token (repeatable)
          --sol-usd <PRICE>        Fallback SOL/USD
          --rps <N>                Max Helius requests per second (default 8; free plan allows 10)
          --concurrency <N>        Parallel downloads (default 4)
          --data <DIR>             Data and cache folder (default ./data)
          --out <DIR>              Output folder for the report and CSVs (default <data>/<DEV_WALLET>)
          -h, --help               Show this help
          -V, --version            Show the version

        Environment:
          HELIUS_API_KEY           API key (instead of --key)
          DEVTRACE_DEBUG=1               Print full error details
        """);
}
