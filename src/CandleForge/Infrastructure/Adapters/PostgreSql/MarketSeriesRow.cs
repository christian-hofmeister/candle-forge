using CandleForge.Application.Contracts;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Represents a market series, including its provider, instrument, interval, onboarding state, and operational flags.
/// </summary>
/// <remarks>
/// This class is used internally by the PostgreSQL adapter to map market series to the database.
/// </remarks>
internal sealed class MarketSeriesRow
{
    public int ProviderId { get; set; }
    public string ProviderCode { get; set; } = MarketProviders.BinanceSpot;
    public string Instrument { get; set; } = null!;
    public int IntervalSeconds { get; set; }
    public DateTimeOffset RequestedStart { get; set; }
    public string OnboardingState { get; set; } = "Pending";
    public bool Enabled { get; set; }
    public bool SyncEnabled { get; set; } = true;
    public bool VerifyEnabled { get; set; } = true;
    public bool RepairEnabled { get; set; } = true;
    public bool StatusEnabled { get; set; } = true;
    public DateTimeOffset? OnboardingVerifiedAt { get; set; }
    public DateTimeOffset? OnboardingVerifiedUntil { get; set; }
    public long? OnboardingMissingIntervals { get; set; }
    public long? OnboardingUnresolvedAnomalyIntervals { get; set; }
    public string? OnboardingNote { get; set; }
    public long Revision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public MarketDataSeries ToContract() => new(new(Instrument, ProviderCode, IntervalSeconds), RequestedStart,
        Enabled, new(SyncEnabled, VerifyEnabled, RepairEnabled, StatusEnabled),
        OnboardingState == "Ready" ? new(OnboardingVerifiedAt!.Value, OnboardingVerifiedUntil!.Value,
            OnboardingMissingIntervals!.Value, OnboardingUnresolvedAnomalyIntervals!.Value, OnboardingNote) : null,
        Revision, CreatedAt, UpdatedAt);

    public void Apply(MarketDataSeries series)
    {
        Enabled = series.Enabled;
        SyncEnabled = series.Operations.Sync;
        VerifyEnabled = series.Operations.Verify;
        RepairEnabled = series.Operations.Repair;
        StatusEnabled = series.Operations.Status;
        OnboardingState = series.Readiness is null ? "Pending" : "Ready";
        OnboardingVerifiedAt = series.Readiness?.VerifiedAt;
        OnboardingVerifiedUntil = series.Readiness?.VerifiedUntil;
        OnboardingMissingIntervals = series.Readiness?.MissingIntervals;
        OnboardingUnresolvedAnomalyIntervals = series.Readiness?.UnresolvedAnomalyIntervals;
        OnboardingNote = series.Readiness?.Note;
    }
}
