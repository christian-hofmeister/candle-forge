using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.EntityFrameworkCore;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;

/// <summary>
/// Represents a PostgreSQL-based market maintenance store that manages maintenance operations for market data series.
/// </summary>
/// <param name="lease">The maintenance lease associated with this store.</param>
/// <param name="operation">The maintenance operation managed by this store.</param>
internal sealed class PostgresMarketMaintenanceStore(
    PostgresMarketMaintenanceLease lease,
    MaintenanceOperation operation) 
        : IMarketMaintenanceStore
{
    private readonly string operationName = operation.ToString();

    /// <summary>
    /// Recovers any maintenance operations that were interrupted and not completed.
    /// </summary>
    /// <param name="now">The current date and time.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>The number of maintenance operations that were marked as interrupted.</returns>
    public Task<int> RecoverInterruptedAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        lease.WithContextAsync((context, token) => context.Maintenance.Where(row => row.Operation == operationName &&
            row.Outcome == nameof(MaintenanceOutcome.Running)).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Outcome, nameof(MaintenanceOutcome.Interrupted))
                .SetProperty(row => row.FinishedAt, row => row.StartedAt > now ? row.StartedAt : now)
                .SetProperty(row => row.ErrorCode, "Interrupted"), token), cancellationToken);

    public Task<IReadOnlyList<MarketSeriesIdentity>> SelectEligibleAsync(CancellationToken cancellationToken) =>
        lease.WithContextAsync<IReadOnlyList<MarketSeriesIdentity>>(async (context, token) =>
        {
            var candidates = await (from series in Eligible(context)
                join maintenance in context.Maintenance.AsNoTracking().Where(row => row.Operation == operationName)
                    on new { series.ProviderId, series.Instrument, series.IntervalSeconds }
                    equals new { maintenance.ProviderId, maintenance.Instrument, maintenance.IntervalSeconds } into attempts
                from attempt in attempts.DefaultIfEmpty()
                let last = (DateTimeOffset?)attempt.StartedAt
                orderby last.HasValue, last, series.ProviderCode, series.Instrument, series.IntervalSeconds
                select new { series.Instrument, series.ProviderCode, series.IntervalSeconds }).ToListAsync(token);
            return candidates.Select(row => new MarketSeriesIdentity(row.Instrument, row.ProviderCode, row.IntervalSeconds)).ToArray();
        }, cancellationToken);

    /// <summary>
    /// Attempts to claim a maintenance operation for the specified market series identity.
    /// </summary>
    /// <param name="identity">The identity of the market series to claim.</param>
    /// <param name="attemptId">The unique identifier for this claim attempt.</param>
    /// <param name="startedAt">The start time of the claim attempt.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>The claimed maintenance operation if successful; otherwise, null.</returns>
    public Task<MaintenanceClaim?> TryClaimAsync(MarketSeriesIdentity identity, Guid attemptId, DateTimeOffset startedAt,
        CancellationToken cancellationToken) => lease.WithContextAsync<MaintenanceClaim?>(async (context, token) =>
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        // Serialize the short eligibility/claim transaction against concurrent administrative changes.
        var providerIds = await context.Database.SqlQuery<int>($"""
            SELECT provider_id AS "Value" FROM market_data_series
            WHERE provider_code={identity.Provider} AND instrument={identity.Instrument} AND interval_seconds={identity.IntervalSeconds}
            FOR UPDATE
            """).ToListAsync(token);
        if (providerIds.Count == 0) return null;
        var providerId = providerIds.Single();
        var series = await Eligible(context).SingleOrDefaultAsync(row => row.ProviderId == providerId &&
            row.Instrument == identity.Instrument && row.IntervalSeconds == identity.IntervalSeconds, token);
        if (series is null) return null;
        var sync = await context.Database.SqlQuery<SyncProgress>($"""
            SELECT start_time AS "Start", cursor_time AS "Cursor", revision AS "Revision"
            FROM sync_progress WHERE provider_id={providerId} AND instrument={identity.Instrument} AND interval_seconds={identity.IntervalSeconds}
            """).SingleOrDefaultAsync(token);
        var attempt = await context.Maintenance.SingleOrDefaultAsync(row => row.ProviderId == providerId &&
            row.Instrument == identity.Instrument && row.IntervalSeconds == identity.IntervalSeconds && row.Operation == operationName, token);
        if (attempt is null)
        {
            attempt = new()
            {
                ProviderId = providerId, Instrument = identity.Instrument, IntervalSeconds = identity.IntervalSeconds,
                Operation = operationName
            };
            context.Maintenance.Add(attempt);
        }
        else if (attempt.Outcome == nameof(MaintenanceOutcome.Running))
            throw new MaintenanceAttemptConcurrencyException();
        attempt.AttemptId = attemptId;
        attempt.StartedAt = startedAt;
        attempt.FinishedAt = null;
        attempt.Outcome = nameof(MaintenanceOutcome.Running);
        attempt.ChildExitCode = null;
        attempt.ScopeStart = null;
        attempt.ScopeEnd = null;
        attempt.ErrorCode = null;
        attempt.ResultSummary = null;
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(series.ToContract(), sync, attemptId, startedAt);
    }, cancellationToken);

    /// <summary>
    /// Completes a previously claimed maintenance operation.
    /// </summary>
    /// <param name="claim">The maintenance claim to complete.</param>
    /// <param name="result">The result of the maintenance operation.</param>
    /// <param name="finishedAt">The completion time of the operation.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task CompleteAsync(MaintenanceClaim claim, MaintenanceExecutionResult result, DateTimeOffset finishedAt,
        CancellationToken cancellationToken)
    {
        if (result.Outcome == MaintenanceOutcome.Running) throw new ArgumentException("Completion requires a terminal outcome.");
        var identity = claim.Series.Identity;
        var summary = result.Summary is null ? null : JsonSerializer.Serialize(result.Summary);
        var succeeded = result.Outcome is MaintenanceOutcome.Succeeded or MaintenanceOutcome.NoWork;
        var scopeStart = result.Scope?.Start;
        var scopeEnd = result.Scope?.End;
        var count = await lease.WithContextAsync((context, token) => context.Maintenance.Where(row =>
            context.Series.Any(series => series.ProviderId == row.ProviderId && series.ProviderCode == identity.Provider &&
                series.Instrument == identity.Instrument && series.IntervalSeconds == identity.IntervalSeconds) &&
            row.Instrument == identity.Instrument && row.IntervalSeconds == identity.IntervalSeconds &&
            row.Operation == operationName && row.AttemptId == claim.AttemptId && row.Outcome == nameof(MaintenanceOutcome.Running))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Outcome, result.Outcome.ToString())
                .SetProperty(row => row.FinishedAt, finishedAt)
                .SetProperty(row => row.ChildExitCode, result.ChildExitCode)
                .SetProperty(row => row.LastSuccessfulAt, row => succeeded ? finishedAt : row.LastSuccessfulAt)
                .SetProperty(row => row.ScopeStart, scopeStart)
                .SetProperty(row => row.ScopeEnd, scopeEnd)
                .SetProperty(row => row.ErrorCode, result.ErrorCode)
                .SetProperty(row => row.ResultSummary, summary), token), cancellationToken);
        if (count != 1) throw new MaintenanceAttemptConcurrencyException();
    }

    /// <summary>
    /// Retrieves the eligible market series for the current maintenance operation.
    /// </summary>
    /// <param name="context">The database context to query.</param>
    /// <returns>An IQueryable of eligible market series rows.</returns>
    private IQueryable<MarketSeriesRow> Eligible(MarketSeriesDbContext context)
    {
        var active = context.Series.AsNoTracking().Where(row => row.Enabled && row.OnboardingState == "Ready");
        return operation switch
        {
            MaintenanceOperation.Sync => active.Where(row => row.SyncEnabled),
            MaintenanceOperation.Verify => active.Where(row => row.VerifyEnabled),
            MaintenanceOperation.Repair => active.Where(row => row.RepairEnabled),
            MaintenanceOperation.Status => active.Where(row => row.StatusEnabled),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }
}
