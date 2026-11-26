using System.Globalization;

namespace DevTrace;

sealed class Options
{
    public string Command { get; private set; } = "run";
    public string Dev { get; private set; } = "";
    public string? ApiKey { get; private set; }
    public string DataDir { get; private set; } = "data";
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

    public bool Online => Command == "run";

    public static Options? Parse(string[] args)
    {
        var o = new Options { ApiKey = Environment.GetEnvironmentVariable("HELIUS_API_KEY") };
        var positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {a}");
            int NextInt() => int.Parse(Next(), CultureInfo.InvariantCulture);
            double NextDouble() => double.Parse(Next(), CultureInfo.InvariantCulture);
            switch (a)
            {
                case "--key": o.ApiKey = Next(); break;
                case "--data": o.DataDir = Next(); break;
                case "--max-tx": o.MaxTx = NextInt(); break;
                case "--max-tokens": o.MaxTokens = NextInt(); break;
                case "--token-tx": o.TokenTx = NextInt(); break;
                case "--deep": o.Deep = NextInt(); break;
                case "--max-funding": o.MaxFunding = NextInt(); break;
                case "--funding-depth": o.FundingDepth = NextInt(); break;
                case "--no-offchain": o.OffChain = false; break;
                case "--no-identity": o.Identity = false; break;
                case "--no-tool-trace": o.TraceTool = false; break;
                case "--tool-max-tx": o.ToolMaxTx = NextInt(); break;
                case "--rps": o.Rps = NextDouble(); break;
                case "--concurrency": o.Concurrency = NextInt(); break;
                case "--sol-usd": o.SolUsd = NextDouble(); break;
                case "--labels": o.LabelsFile = Next(); break;
                case "--quote-price":
                    var kv = Next().Split('=', 2);
                    if (kv.Length != 2) throw new ArgumentException("--quote-price expects MINT=SOL_PER_TOKEN");
                    o.QuotePrices[kv[0]] = double.Parse(kv[1], CultureInfo.InvariantCulture);
                    break;
                case "-h" or "--help": return null;
                default:
                    if (a.StartsWith("--")) { Console.Error.WriteLine($"Unknown option: {a}"); return null; }
                    positional.Add(a);
                    break;
            }
        }

        if (positional.Count == 2 && positional[0] is "run" or "report") { o.Command = positional[0]; o.Dev = positional[1]; }
        else if (positional.Count == 1) o.Dev = positional[0];
        else return null;

        if (o.Dev.Length is < 32 or > 44) { Console.Error.WriteLine($"'{o.Dev}' does not look like a Solana address."); return null; }
        if (string.IsNullOrWhiteSpace(o.ApiKey)) o.ApiKey = null;
        if (o.TokenTx < 20) o.TokenTx = 20;
        return o;
    }

    public static void PrintUsage() => Console.WriteLine("""
        DevTrace: investigates a token-launching wallet (dev), every token it created, every early buyer,
        the bundler/operator cluster and how the wallets are funded and linked.

        Usage:
          dotnet run -c Release -- [run|report] <DEV_WALLET> [options]

        Commands:
          run      Download what is missing (cached, resumable), then write the report (default)
          report   Only rebuild the report from cached data (no API calls)

        Options:
          --key <KEY>              Helius API key (or env HELIUS_API_KEY)
          --max-tokens <N>         Analyse only the N most recent launches (default: all)
          --token-tx <N>           Transactions downloaded per token, from its creation (default 300)
          --deep <N>               Full histories of the N biggest operator wallets (default 3)
          --max-funding <N>        Wallets whose first funder is looked up (default 80)
          --funding-depth <N>      Funder-of-funder levels for the cluster (default 2)
          --max-tx <N>             Cap for the dev's own history (default 150000)
          --tool-max-tx <N>        Cap for the launcher fee wallet trace (default 30000)
          --no-tool-trace          Skip tracing the launcher fee wallet (other dev wallets using it)
          --no-offchain            Skip downloading token metadata JSON (socials, description)
          --no-identity            Skip Helius Wallet Identity labels (paid plans only)
          --labels <FILE>          CSV "address,label" with your own labels (e.g. from Solscan)
          --quote-price MINT=X     Fallback SOL price for a quote token (repeatable)
          --sol-usd <PRICE>        Fallback SOL/USD
          --rps <N>                Max Helius requests per second (default 8; free plan allows 10)
          --concurrency <N>        Parallel downloads (default 4)
          --data <DIR>             Data folder (default ./data)
        """);
}
