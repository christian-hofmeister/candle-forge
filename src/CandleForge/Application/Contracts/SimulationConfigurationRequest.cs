using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record SimulationConfigurationRequest
{
    public int SchemaVersion { get; init; } = 1;
    public string? StrategyVersion { get; init; }
    public string Provider { get; init; } = MarketProviders.Coinbase;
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

    public SimulationRequest ToRequest()
    {
        if (SchemaVersion != 1)
            throw new ArgumentException("Unsupported simulation configuration schema version.");
        IStrategyParameters parameters = Strategy switch
        {
            "breakout" when DropPercent is null && CooldownAfterStopLossBars == 0 => new BreakoutParameters(LookbackBars,
                HoldingBars, AllocationPercent, TakeProfitPercent,
                StopLossPercent, ScaleInLossPercent, ScaleInAllocationPercent),
            "mean-reversion" when ScaleInLossPercent is null && ScaleInAllocationPercent is null
                => new MeanReversionParameters(LookbackBars,
                    DropPercent ?? throw new ArgumentException("Mean reversion requires dropPercent."),
                    HoldingBars, AllocationPercent, TakeProfitPercent, StopLossPercent,
                    CooldownAfterStopLossBars),
            _ => throw new ArgumentException("Unknown strategy or incompatible strategy parameters.")
        };
        var request = new SimulationRequest(new(Instrument, IntervalSeconds, Start, End, Provider),
            InitialCapital, parameters,
            FeeRate, SlippageRate);
        request.Validate();
        if (StrategyVersion is not null && StrategyVersion != request.CreateStrategy().Version)
            throw new ArgumentException("The requested strategy version does not match the supplied parameters.");
        return request;
    }
}
