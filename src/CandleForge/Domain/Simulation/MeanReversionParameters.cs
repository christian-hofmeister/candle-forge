namespace CandleForge.Domain;

public sealed record MeanReversionParameters(int LookbackBars = 24, decimal DropPercent = 5m,
    int HoldingBars = 24, decimal AllocationPercent = 20m,
    decimal? TakeProfitPercent = 2m, decimal? StopLossPercent = 4m, int CooldownAfterStopLossBars = 0) : IStrategyParameters
{
    public void Validate()
    {
        if (CooldownAfterStopLossBars < 0) throw new ArgumentException("Cooldown after stop loss must be non-negative.");
        if (LookbackBars < 1 || HoldingBars < 1 || AllocationPercent <= 0 || AllocationPercent > 100 ||
            DropPercent <= 0 || DropPercent >= 100 || TakeProfitPercent <= 0 || StopLossPercent <= 0 || StopLossPercent >= 100)
            throw new ArgumentException("Invalid mean-reversion parameters: positive lookback/holding, allocation in (0,100], drop/stop in (0,100), positive optional profit target required.");
    }
}
