using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record SimulationRequest(ImportRequest Market, decimal InitialCapital, IStrategyParameters Parameters,
    decimal FeeRate = 0.006m, decimal SlippageRate = 0.001m)
{
    public ITradingStrategy CreateStrategy() => Parameters switch
    {
        BreakoutParameters breakout => new BreakoutStrategy(breakout, FeeRate, SlippageRate),
        MeanReversionParameters meanReversion => new MeanReversionStrategy(meanReversion, FeeRate, SlippageRate),
        _ => throw new ArgumentException("Unsupported strategy parameters.")
    };

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Market);
        ArgumentNullException.ThrowIfNull(Parameters);
        Parameters.Validate();
        if (InitialCapital <= 0 || FeeRate < 0 || FeeRate >= 1 || SlippageRate < 0 || SlippageRate >= 1)
            throw new ArgumentException("Capital must be positive and fee/slippage rates must be in [0, 1).");
    }
}
