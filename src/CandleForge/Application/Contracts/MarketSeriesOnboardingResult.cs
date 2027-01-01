namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents the result of onboarding a market series, including archive progress, sync results, and assessment.
/// </summary>
/// <param name="Series">The market data series being onboarded.</param>
/// <param name="Archives">The progress of archiving the series.</param>
/// <param name="Sync">The result of synchronizing the series, if available.</param>
/// <param name="Assessment">The assessment of the series, if available.</param>
/// <param name="Reason">The reason for the onboarding result, if any.</param>
public sealed record MarketSeriesOnboardingResult(
    MarketDataSeries Series, 
    MarketSeriesArchiveProgress Archives,
    SyncResult? Sync, 
    MarketSeriesAssessment? Assessment, 
    string? Reason)
{
    public int ExitCode => Assessment?.ExitCode ?? 2;
}
