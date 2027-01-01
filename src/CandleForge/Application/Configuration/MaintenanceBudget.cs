namespace CandleForge.Application.Configuration;

/// <summary>
/// Represents the maintenance budget configuration, including job and per-series time allocations.
/// </summary>
public sealed class MaintenanceBudget
{
    public TimeSpan Job { get; set; }
    public TimeSpan PerSeries { get; set; }
    public bool IsValid(TimeSpan hardTimeout, TimeSpan cleanup) => Job > TimeSpan.Zero &&
        PerSeries > TimeSpan.Zero && PerSeries <= Job && Job <= hardTimeout - cleanup - cleanup;
}
