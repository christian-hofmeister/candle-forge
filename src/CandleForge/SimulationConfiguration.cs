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
        var request = new SimulationRequest(new(configuration.Instrument, configuration.IntervalSeconds, configuration.Start, configuration.End),
            configuration.InitialCapital, new BreakoutParameters(configuration.LookbackBars, configuration.HoldingBars,
                configuration.AllocationPercent, configuration.TakeProfitPercent, configuration.StopLossPercent,
                configuration.ScaleInLossPercent, configuration.ScaleInAllocationPercent),
            configuration.FeeRate, configuration.SlippageRate);
        request.Validate();
        return request;
    }
}
