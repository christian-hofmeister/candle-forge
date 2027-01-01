using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

/// <summary>
/// Use case for onboarding a market series, including archive import, REST synchronization, and status assessment.
/// </summary>
public sealed class OnboardMarketSeries(ManageMarketSeries management, IMarketSeriesRegistry registry,
    IMarketSeriesOnboardingStore state, IArchivePlanner planner, ImportBinanceArchives archives,
    TrackRestSynchronization sync, BuildMarketStatus status, TimeProvider clock, IOptions<ArchiveImportOptions> archiveOptions)
{
    /// <summary>
    /// Executes the onboarding process for a market series, including archive import, REST synchronization, and status assessment.
    /// </summary>
    /// <param name="identity">The identity of the market series to onboard.</param>
    /// <param name="archiveUntil">The UTC timestamp until which archives should be imported.</param>
    /// <param name="syncStart">The UTC timestamp from which REST synchronization should start.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result of the onboarding process.</returns>
    public async Task<MarketSeriesOnboardingResult> ExecuteAsync(MarketSeriesIdentity identity, DateTimeOffset archiveUntil,
        DateTimeOffset syncStart, CancellationToken cancellationToken)
    {
        var series = await management.ShowAsync(identity, cancellationToken);
        if (series.Enabled)
            throw new MarketSeriesOperationException("Disable the market series before onboarding. Use series enable to adopt existing verified history.");
        identity.ValidateBaseline(archiveUntil);
        identity.ValidateBaseline(syncStart);
        var now = clock.GetUtcNow();
        var cutoff = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMinute));
        if (archiveUntil < series.RequestedStart || archiveUntil > cutoff || syncStart < series.RequestedStart ||
            syncStart > archiveUntil || syncStart >= cutoff)
            throw new MarketSeriesOperationException("Archive and REST boundaries must cover the registered baseline without skipping an interval, and REST must start before the completed cutoff.");
        if (!archiveOptions.Value.IsValid())
            throw new ArgumentException("Invalid archive import settings.");
        var existing = await state.ReadStateAsync(identity, cancellationToken);
        ValidateHandoff(existing, archiveUntil, syncStart);

        var progress = new MarketSeriesArchiveProgress();
        if (archiveUntil > series.RequestedStart)
        {
            var request = new ImportRequest(identity.Instrument, identity.IntervalSeconds, series.RequestedStart, archiveUntil, identity.Provider);
            var cursor = request.Start;
            foreach (var batch in planner.Plan(request, now).Chunk(archiveOptions.Value.MaxArchives))
            {
                // Preserve archive source boundaries so repeated onboarding reuses exactly the same work identities.
                foreach (var item in batch)
                {
                    if (item.Market.Start != cursor || item.Market.End > archiveUntil)
                        throw new InvalidDataException("The archive plan is not contiguous.");
                    cursor = item.Market.End;
                }
                var result = await archives.ExecuteAsync(identity.Instrument, batch[0].Market.Start, batch[^1].Market.End, cancellationToken);
                progress = progress.Add(result);
                if (result.MissingArchives > 0 || result.UnpublishedArchives > 0)
                    return new(series, progress, null, null, "Archive coverage is incomplete. Resume onboarding with available archives; REST initialization was not started.");
            }
            if (cursor != archiveUntil || !await state.HasCompletedArchivesAsync(identity, series.RequestedStart, archiveUntil, cancellationToken))
                return new(series, progress, null, null, "The requested archive range has not been fully processed. REST initialization was not started.");
        }

        // The existing sync cursor may have been established by a manual command while importing.
        existing = await state.ReadStateAsync(identity, cancellationToken);
        ValidateHandoff(existing, archiveUntil, syncStart);
        var syncResult = await sync.ExecuteAsync(identity.Instrument, existing.Sync?.Start ?? syncStart, cancellationToken);
        var assessment = await AssessAsync(series, false, false, null, cancellationToken);
        return new(assessment.Series, progress, syncResult, assessment, assessment.Reason);
    }

    /// <summary>
    /// Enables a market series, optionally accepting unresolved issues with a note.
    /// </summary>
    /// <param name="identity">The identity of the market series to enable.</param>
    /// <param name="acceptUnresolved">Whether to accept unresolved issues.</param>
    /// <param name="note">An optional note explaining the acceptance of unresolved issues.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The assessment of the market series after enabling.</returns>
    public async Task<MarketSeriesAssessment> EnableAsync(MarketSeriesIdentity identity, bool acceptUnresolved,
        string? note, CancellationToken cancellationToken)
    {
        if (acceptUnresolved && (string.IsNullOrWhiteSpace(note) || note.Length > 1024) || !acceptUnresolved && note is not null)
            throw new MarketSeriesOperationException("Use --accept-unresolved together with a nonempty --note of at most 1024 characters.");
        var series = await management.ShowAsync(identity, cancellationToken);
        return await AssessAsync(series, true, acceptUnresolved, note, cancellationToken);
    }

    /// <summary>
    /// Assesses the readiness of a market series, optionally enabling it and accepting unresolved issues with a note.
    /// </summary>
    /// <param name="series">The market data series to assess.</param>
    /// <param name="enable">Whether to enable the market series.</param>
    /// <param name="acceptUnresolved">Whether to accept unresolved issues.</param>
    /// <param name="note">An optional note explaining the acceptance of unresolved issues.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The assessment of the market series.</returns>
    private async Task<MarketSeriesAssessment> AssessAsync(MarketDataSeries series, bool enable, bool acceptUnresolved,
        string? note, CancellationToken cancellationToken)
    {
        var identity = series.Identity;
        var persisted = await state.ReadStateAsync(identity, cancellationToken);
        var syncProgress = persisted.Sync ?? throw new MarketSeriesOperationException("No committed REST synchronization progress exists. Complete onboarding or initialize REST sync explicitly.", 2);
        var cutoff = syncProgress.Cursor;
        if (cutoff <= series.RequestedStart || syncProgress.Start >= cutoff)
            throw new MarketSeriesOperationException("The persisted synchronization cursor does not cover a nonempty initialized range.", 2);
        var report = await status.ExecuteAsync(identity.Provider, identity.Instrument, identity.IntervalSeconds,
            series.RequestedStart, cutoff, cancellationToken);
        var verification = report.Verification;
        if (report.Progress.SyncStart != syncProgress.Start || report.Progress.SyncCursor is null || report.Progress.SyncCursor < cutoff)
            return new(series, report, false, "Synchronization progress changed during verification. Retry the assessment.");
        if (HasStructuralFindings(verification) || verification.Actual == 0 || verification.Expected == 0)
            return new(series, report, false, "Readiness requires documented, nonempty valid market data, enforced identity and no structural or provenance findings.");
        var missing = verification.Missing;
        var anomalies = verification.ArchiveAnomalies.UnresolvedIntervals;
        if (missing > 0 || anomalies > 0)
        {
            if (!acceptUnresolved)
                return new(series, report, false, "Unresolved intervals remain. Repair them or explicitly enable with --accept-unresolved and --note.");
            // Acknowledgement cannot conceal a skipped pre-REST history. Existing fully verified data
            // is acceptable even if it came from an older ingestion path without completed archive work.
            if (syncProgress.Start > series.RequestedStart &&
                !await state.HasCompletedArchivesAsync(identity, series.RequestedStart, syncProgress.Start, cancellationToken))
            {
                var prefix = await status.ExecuteAsync(identity.Provider, identity.Instrument, identity.IntervalSeconds,
                    series.RequestedStart, syncProgress.Start, cancellationToken);
                if (prefix.Verification.ExitCode != 0)
                    return new(series, report, false, "Pre-REST history has not been fully processed or verified. Complete archive onboarding before accepting unresolved intervals.");
            }
        }

        var current = await state.ReadStateAsync(identity, cancellationToken);
        if (current.Sync is null || current.Sync.Start != syncProgress.Start || current.Sync.Cursor < cutoff ||
            !CoverageStillValid(verification.Coverage, current.Coverage, cutoff))
            return new(series, report, false, "Coverage or committed progress changed during verification. Retry the assessment.");
        var readiness = new MarketSeriesReadiness(verification.VerifiedAt, cutoff, missing, anomalies,
            missing > 0 || anomalies > 0 ? note : null);
        var updated = await registry.UpdateAsync(series with { Readiness = readiness, Enabled = enable }, cancellationToken);
        return new(updated, report, true, null);
    }

    /// <summary>
    /// Validates the handoff between archive import and REST synchronization, ensuring that the existing baseline and documented coverage are consistent.
    /// </summary>
    /// <param name="persisted">The persisted state of the market series.</param>
    /// <param name="archiveUntil">The UTC timestamp until which archives should be imported.</param>
    /// <param name="syncStart">The UTC timestamp from which REST synchronization should start.</param>
    /// <exception cref="MarketSeriesOperationException">Thrown if the handoff validation fails.</exception>
    private static void ValidateHandoff(MarketSeriesPersistedState persisted, DateTimeOffset archiveUntil, DateTimeOffset syncStart)
    {
        var baseline = persisted.Sync?.Start ?? syncStart;
        if (baseline > archiveUntil)
            throw new MarketSeriesOperationException("The existing REST baseline is later than the selected archive endpoint; continue the archive import or adopt verified existing history.");
        if (persisted.Coverage is null || persisted.Coverage.DocumentedUntil < baseline)
            throw new MarketSeriesOperationException("Documented coverage must reach the REST initialization boundary. Review and document coverage before continuing.");
    }

    private static bool HasStructuralFindings(VerificationReport report) => report.Coverage is null ||
        report.UnknownIntervals != 0 || report.Invalid != 0 || report.Unexpected != 0 ||
        report.ProvenanceConflicts != 0 || !report.UniqueIdentityEnforced;

    private static bool CoverageStillValid(MarketCoverage? verified, MarketCoverage? current, DateTimeOffset cutoff) =>
        verified is not null && current is not null && current.DocumentedUntil >= cutoff &&
        current.ListedAt == verified.ListedAt && current.DelistedAt == verified.DelistedAt &&
        current.Evidence == verified.Evidence && current.Exceptions.SequenceEqual(verified.Exceptions);
}
