using System.Data;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Provides PostgreSQL-based implementations for managing market series registration, coverage, and onboarding.
/// </summary>
public sealed partial class PostgresMarketSeriesRegistry
{
    /// <summary>
    /// Provides PostgreSQL-based implementations for reading the persisted state and checking completed archives for market series.
    /// </summary>
    public async Task<MarketSeriesPersistedState> ReadStateAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var coverage = await ReadCoverageAsync(identity, cancellationToken);
        var sync = await context.Database.SqlQuery<SyncProgress>($"""
            SELECT s.start_time AS "Start", s.cursor_time AS "Cursor", s.revision AS "Revision"
            FROM sync_progress s JOIN providers p ON p.id=s.provider_id
            WHERE p.code={identity.Provider} AND s.instrument={identity.Instrument} AND s.interval_seconds={identity.IntervalSeconds}
            """).SingleOrDefaultAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(coverage, sync);
    }

    /// <summary>
    /// Checks if the specified market series has completed archive imports for the given time range.
    /// </summary>
    /// <param name="identity">The identity of the market series.</param>
    /// <param name="start">The start of the time range.</param>
    /// <param name="end">The end of the time range.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>True if the archive imports are completed for the specified range; otherwise, false.</returns>
    public async Task<bool> HasCompletedArchivesAsync(MarketSeriesIdentity identity, DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken)
    {
        if (start >= end) return true;
        return await context.Database.SqlQuery<bool>($"""
            SELECT COALESCE(range_agg(tstzrange(r.requested_start,r.requested_end,'[)'))
                @> tstzrange({start},{end},'[)'), false) AS "Value"
            FROM import_work w JOIN import_runs r ON r.id=w.run_id JOIN providers p ON p.id=r.provider_id
            WHERE p.code={identity.Provider} AND r.instrument={identity.Instrument} AND r.interval_seconds={identity.IntervalSeconds}
                AND w.state='Completed' AND r.source_id IS NOT NULL AND r.requested_start < {end} AND r.requested_end > {start}
            """).SingleAsync(cancellationToken);
    }

    /// <summary>
    /// Ensures that the specified market series has valid registration coverage, inserting new coverage if provided.
    /// </summary>
    /// <param name="identity">The identity of the market series.</param>
    /// <param name="providerId">The provider ID associated with the market series.</param>
    /// <param name="requestedStart">The requested start time for the market series.</param>
    /// <param name="evidence">Optional coverage evidence to be inserted.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="MarketSeriesOperationException">Thrown if the coverage is invalid or missing.</exception>
    private async Task EnsureRegistrationCoverageAsync(MarketSeriesIdentity identity, int providerId, DateTimeOffset requestedStart,
        MarketSeriesCoverageEvidence? evidence, CancellationToken cancellationToken)
    {
        if (evidence is not null)
        {
            // V11's existing coverage trigger records this explicit operator-authored insert.
            // Repeated registration never overwrites later coverage extensions or corrections.
            await context.Database.ExecuteSqlAsync($"""
                INSERT INTO market_coverage(provider_id,instrument,interval_seconds,listed_at,documented_until,evidence)
                VALUES({providerId},{identity.Instrument},{identity.IntervalSeconds},{evidence.ListedAt},{evidence.DocumentedUntil},{evidence.Evidence})
                ON CONFLICT(provider_id,instrument,interval_seconds) DO NOTHING
                """, cancellationToken);
        }
        var coverage = await ReadCoverageAsync(identity, cancellationToken)
            ?? throw new MarketSeriesOperationException("No documented coverage exists for this series. Supply listing and coverage evidence when registering it.");
        new MarketSeriesCoverageEvidence(coverage.ListedAt, coverage.DocumentedUntil, coverage.Evidence).Validate(requestedStart);
        if (coverage.DelistedAt <= requestedStart)
            throw new MarketSeriesOperationException("The requested baseline is on or after the documented delisting date.");
        if (evidence is not null && (coverage.ListedAt != evidence.ListedAt ||
            coverage.DocumentedUntil < evidence.DocumentedUntil || coverage.Evidence != evidence.Evidence || coverage.DelistedAt is not null))
            throw new MarketSeriesOperationException("Existing coverage differs from the supplied evidence. Review its audit history and use --adopt-existing to preserve it.");
    }

    /// <summary>
    /// Reads the coverage information for the specified market series from the database.
    /// </summary>
    /// <param name="identity">The identity of the market series.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The market coverage if found; otherwise, null.</returns>
    private async Task<MarketCoverage?> ReadCoverageAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken)
    {
        var header = await context.Database.SqlQuery<CoverageHeader>($"""
            SELECT c.listed_at AS "ListedAt", c.delisted_at AS "DelistedAt", c.documented_until AS "DocumentedUntil", c.evidence AS "Evidence"
            FROM market_coverage c JOIN providers p ON p.id=c.provider_id
            WHERE p.code={identity.Provider} AND c.instrument={identity.Instrument} AND c.interval_seconds={identity.IntervalSeconds}
            """).SingleOrDefaultAsync(cancellationToken);
        if (header is null) return null;
        var exceptions = await context.Database.SqlQuery<CoverageWindow>($"""
            SELECT c.start_time AS "Start", c.end_time AS "End", c.evidence AS "Evidence"
            FROM market_coverage_exceptions c JOIN providers p ON p.id=c.provider_id
            WHERE p.code={identity.Provider} AND c.instrument={identity.Instrument} AND c.interval_seconds={identity.IntervalSeconds}
            """).OrderBy(row => row.Start).Take(1001).ToListAsync(cancellationToken);
        if (exceptions.Count > 1000)
            throw new MarketSeriesOperationException("Too many coverage exceptions to assess safely.");
        return new(header.ListedAt, header.DelistedAt, header.DocumentedUntil, header.Evidence, exceptions);
    }

    private sealed record CoverageHeader(DateTimeOffset ListedAt, DateTimeOffset? DelistedAt, DateTimeOffset DocumentedUntil, string Evidence);
}
