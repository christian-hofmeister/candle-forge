namespace CandleForge.Domain;

public sealed record BreakoutParameters(int LookbackBars = 24, int HoldingBars = 24, decimal AllocationPercent = 20m)
{
    public void Validate()
    {
        if (LookbackBars < 1 || HoldingBars < 1 || AllocationPercent <= 0 || AllocationPercent > 100)
            throw new ArgumentException("Lookback and holding bars must be positive; allocation must be in (0, 100].");
    }
}
