using System.Text.Json;
using System.Text.Json.Serialization;
using CandleForge.Application;
using CandleForge.Domain;

namespace CandleForge;

public sealed record SimulationConfiguration
{
    public required string Instrument { get; init; }
    public required int IntervalSeconds { get; init; }
    public required DateTimeOffset Start { get; init; }
    public required DateTimeOffset End { get; init; }
    public required decimal InitialCapital { get; init; }
    public string Strategy { get; init; } = "breakout";
    public decimal? DropPercent { get; init; }
    public int CooldownAfterStopLossBars { get; init; }
    public int LookbackBars { get; init; } = 24;
    public int HoldingBars { get; init; } = 24;
    public decimal AllocationPercent { get; init; } = 20m;
    public decimal? TakeProfitPercent { get; init; }
    public decimal? StopLossPercent { get; init; }
    public decimal? ScaleInLossPercent { get; init; }
    public decimal? ScaleInAllocationPercent { get; init; }
    public decimal FeeRate { get; init; } = 0.006m;
    public decimal SlippageRate { get; init; } = 0.001m;

    public static async Task<SimulationRequest> LoadAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var configuration = await JsonSerializer.DeserializeAsync<SimulationConfiguration>(stream, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new ArgumentException("Simulation configuration must be a JSON object.");
        IStrategyParameters parameters = configuration.Strategy switch
        {
            "breakout" when configuration.DropPercent is null && configuration.CooldownAfterStopLossBars == 0 => new BreakoutParameters(configuration.LookbackBars,
                configuration.HoldingBars, configuration.AllocationPercent, configuration.TakeProfitPercent,
                configuration.StopLossPercent, configuration.ScaleInLossPercent, configuration.ScaleInAllocationPercent),
            "mean-reversion" when configuration.ScaleInLossPercent is null && configuration.ScaleInAllocationPercent is null
                => new MeanReversionParameters(configuration.LookbackBars,
                    configuration.DropPercent ?? throw new ArgumentException("Mean reversion requires dropPercent."),
                    configuration.HoldingBars, configuration.AllocationPercent, configuration.TakeProfitPercent, configuration.StopLossPercent,
                    configuration.CooldownAfterStopLossBars),
            _ => throw new ArgumentException("Unknown strategy or incompatible strategy parameters.")
        };
        var request = new SimulationRequest(new(configuration.Instrument, configuration.IntervalSeconds, configuration.Start, configuration.End),
            configuration.InitialCapital, parameters,
            configuration.FeeRate, configuration.SlippageRate);
        request.Validate();
        return request;
    }
}
