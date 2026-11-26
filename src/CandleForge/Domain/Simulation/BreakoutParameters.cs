namespace CandleForge.Domain;

public sealed record BreakoutParameters(int LookbackBars = 24, int HoldingBars = 24, decimal AllocationPercent = 20m,
    decimal? TakeProfitPercent = null, decimal? StopLossPercent = null,
    decimal? ScaleInLossPercent = null, decimal? ScaleInAllocationPercent = null) : IStrategyParameters
{
    public void Validate()
    {
        if (LookbackBars < 1 || HoldingBars < 1 || AllocationPercent <= 0 || AllocationPercent > 100)
            throw new ArgumentException("Lookback and holding bars must be positive; allocation must be in (0, 100].");
        if (TakeProfitPercent <= 0 || StopLossPercent <= 0 || StopLossPercent >= 100)
            throw new ArgumentException("Take profit must be positive; stop loss must be in (0, 100). Omit a target to disable it.");
        if (ScaleInLossPercent.HasValue != ScaleInAllocationPercent.HasValue ||
            ScaleInLossPercent <= 0 || ScaleInLossPercent >= 100 || ScaleInAllocationPercent <= 0 || ScaleInAllocationPercent > 100)
            throw new ArgumentException("Scale-in requires a loss threshold in (0, 100) and an allocation in (0, 100].");
        if (ScaleInLossPercent is { } scaleIn && StopLossPercent is { } stopLoss && scaleIn >= stopLoss)
            throw new ArgumentException("The scale-in loss threshold must be below the stop-loss threshold.");
    }
}
