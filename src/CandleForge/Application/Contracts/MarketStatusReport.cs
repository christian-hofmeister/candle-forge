namespace CandleForge.Application.Contracts;

public sealed record MarketStatusMetadata(
    DateTimeOffset? EarliestCandle,
    DateTimeOffset? LatestCompletedCandle,
    DateTimeOffset? RequestedStart,
    DateTimeOffset? SyncStart,
    DateTimeOffset? SyncCursor,
    DateTimeOffset? LastCommittedSyncPage,
    DateTimeOffset? LastSuccessfulSync,
    DateTimeOffset? LastSyncAttempt,
    string? LastSyncOutcome);

public sealed record MarketStatusReport(VerificationReport Verification, MarketStatusMetadata Progress)
{
    public decimal? CompletenessPercentage => Verification.UnknownIntervals == 0 && Verification.Expected > 0
        ? 100m * (Verification.Expected - Verification.Missing) / Verification.Expected : null;
    public string CoverageState => Verification.UnknownIntervals > 0 ? "Unknown" :
        Verification.Expected == 0 ? "ValidEmptyRange" : "Documented";
    public string FindingsState => "FreshSnapshot";
    public string SyncFreshness => Progress.SyncCursor is not { } cursor ? "Unknown" :
        Verification.VerifiedAt - cursor > TimeSpan.FromMinutes(10) ? "Stale" : "Current";
    public int ExitCode => Verification.ExitCode != 0 ||
        Progress.LastSyncOutcome is "Failed" or "Running" or "Unresolved" ||
        SyncFreshness == "Stale" ? 2 : 0;
}
