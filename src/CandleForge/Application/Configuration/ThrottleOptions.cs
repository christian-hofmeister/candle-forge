namespace CandleForge.Application.Configuration;

public sealed class ThrottleOptions
{
    public Dictionary<string, ThrottlePolicy> Policies { get; set; } = new()
    {
        ["BinanceRest"] = new() { 
            Provider = "binance-spot", 
            Service = "rest", 
            RequestCost = 2,
            MinimumInterval = TimeSpan.FromMilliseconds(250), 
            Windows = new() { [0] = new() { Seconds = 60, Capacity = 1200 } } 
        },
        ["BinanceArchives"] = new() { 
            Provider = "binance-spot", 
            Service = "archives", 
            MinimumInterval = TimeSpan.FromMilliseconds(250) 
        },
        ["Coinbase"] = new() { 
            Provider = "coinbase-advanced", 
            Service = "rest", 
            MinimumInterval = TimeSpan.FromMilliseconds(250) 
        }
    };

    public bool IsValid() => new[] 
    { 
        "BinanceRest", 
        "BinanceArchives", 
        "Coinbase" 
    }.All(Policies.ContainsKey) &&
        Policies.Values.All(p => p.IsValid()) && 
        Policies.Values.GroupBy(p => (p.Provider, p.Service, p.Scope))
            .All(g => g.Count() == 1);
}
