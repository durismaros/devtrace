using System.Text.Json;
using DevTrace.Helius;

namespace DevTrace.Collect;

/// <summary>A wallet's SOL balance at a point in time.</summary>
sealed record Balance(double Sol, DateTimeOffset At);

/// <summary>Current SOL balances (getBalance, 1 credit each). Online runs refresh them; offline reports reuse the last value.</summary>
sealed class Balances(HeliusClient? client, string cacheDir)
{
    readonly string _path = Path.Combine(cacheDir, "balances.json");

    public async Task<Dictionary<string, Balance>> GetAsync(IEnumerable<string> addresses)
    {
        var cached = File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, Balance>>(File.ReadAllText(_path)) ?? new() : new();
        var wanted = addresses.Distinct().ToList();
        if (client is not null)
        {
            foreach (var a in wanted)
            {
                try { cached[a] = new Balance(await client.GetBalanceSolAsync(a), DateTimeOffset.UtcNow); }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) { Log.Warn($"Balance of {Fmt.Short(a)}: {ex.Message}"); }
            }
            File.WriteAllText(_path, JsonSerializer.Serialize(cached, Json.Indented));
        }
        return wanted.Where(cached.ContainsKey).ToDictionary(a => a, a => cached[a]);
    }
}
