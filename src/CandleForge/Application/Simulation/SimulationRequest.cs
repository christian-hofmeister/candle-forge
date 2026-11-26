using CandleForge.Domain;

namespace CandleForge.Application;

public sealed record SimulationRequest(ImportRequest Market, decimal InitialCapital, BreakoutParameters Parameters,
    decimal FeeRate = 0.006m, decimal SlippageRate = 0.001m)
{
    public void Validate()
    {
        Parameters.Validate();
        if (InitialCapital <= 0 || FeeRate < 0 || FeeRate >= 1 || SlippageRate < 0 || SlippageRate >= 1)
            throw new ArgumentException("Capital must be positive and fee/slippage rates must be in [0, 1).");
    }
}
