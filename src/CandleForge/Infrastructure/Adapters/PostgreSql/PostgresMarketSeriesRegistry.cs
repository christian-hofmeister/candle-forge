using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Implements the market series registry using PostgreSQL as the underlying storage.
/// </summary>
/// <remarks>
/// This class is used internally by the PostgreSQL adapter to manage market series registrations and updates.
/// </remarks>
public sealed partial class PostgresMarketSeriesRegistry(MarketSeriesDbContext context) : IMarketSeriesRegistry, IMarketSeriesOnboardingStore
{
    public Task<MarketDataSeries> RegisterAsync(MarketSeriesIdentity identity, DateTimeOffset requestedStart,
        CancellationToken cancellationToken) => RegisterCoreAsync(identity, requestedStart, null, false, cancellationToken);

    public Task<MarketDataSeries> RegisterWithCoverageAsync(MarketSeriesIdentity identity, DateTimeOffset requestedStart,
        MarketSeriesCoverageEvidence? evidence, CancellationToken cancellationToken) =>
        RegisterCoreAsync(identity, requestedStart, evidence, true, cancellationToken);

    private async Task<MarketDataSeries> RegisterCoreAsync(MarketSeriesIdentity identity, DateTimeOffset requestedStart,
        MarketSeriesCoverageEvidence? evidence, bool requireCoverage, CancellationToken cancellationToken)
    {
        identity.ValidateBaseline(requestedStart);
        evidence?.Validate(requestedStart);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        // A provider may also be created concurrently by an existing ingestion adapter.
        await context.Database.ExecuteSqlAsync(
            $"INSERT INTO providers(code) VALUES ({identity.Provider}) ON CONFLICT(code) DO NOTHING", cancellationToken);
        var providerId = await context.Providers.AsNoTracking().Where(row => row.Code == identity.Provider)
            .Select(row => row.Id).SingleAsync(cancellationToken);
        if (requireCoverage)
            await EnsureRegistrationCoverageAsync(identity, providerId, requestedStart, evidence, cancellationToken);
        var existing = await FindRowAsync(identity, cancellationToken);
        if (existing is not null)
        {
            var result = MatchRegistration(existing, requestedStart);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }

        var row = new MarketSeriesRow
        {
            ProviderId = providerId,
            ProviderCode = identity.Provider,
            Instrument = identity.Instrument,
            IntervalSeconds = identity.IntervalSeconds,
            RequestedStart = requestedStart
        };
        context.Series.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return row.ToContract();
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "market_data_series_pkey" })
        {
            // EF rolls back the failed insert to its transaction savepoint. Re-read the winner.
            context.Entry(row).State = EntityState.Detached;
            var winner = await FindRowAsync(identity, cancellationToken) ?? throw new MarketSeriesConcurrencyException();
            var result = MatchRegistration(winner, requestedStart);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            context.Entry(row).State = EntityState.Detached;
        }
    }

    public async Task<MarketDataSeries?> FindAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken) =>
        (await FindRowAsync(identity, cancellationToken))?.ToContract();

    public async Task<IReadOnlyList<MarketDataSeries>> ListAsync(CancellationToken cancellationToken)
    {
        var rows = await context.Series.AsNoTracking().OrderBy(row => row.ProviderCode)
            .ThenBy(row => row.Instrument).ThenBy(row => row.IntervalSeconds).ToListAsync(cancellationToken);
        return rows.Select(row => row.ToContract()).ToArray();
    }

    public async Task<MarketDataSeries> UpdateAsync(MarketDataSeries series, CancellationToken cancellationToken)
    {
        series.Identity.ValidateBaseline(series.RequestedStart);
        series.Readiness?.Validate(series.RequestedStart);
        if (series.Enabled && !series.IsReady)
            throw new InvalidOperationException("Complete onboarding before enabling a market series.");
        var row = await FindRowAsync(series.Identity, cancellationToken)
            ?? throw new InvalidOperationException("Market series is not registered.");
        if (row.Revision != series.Revision)
            throw new MarketSeriesConcurrencyException();
        if (row.RequestedStart != series.RequestedStart || row.OnboardingState == "Ready" && !series.IsReady)
            throw new InvalidOperationException("Changing the historical baseline or clearing accepted readiness requires re-onboarding.");
        context.Series.Attach(row);
        try
        {
            row.Apply(series);
            await context.SaveChangesAsync(cancellationToken);
            return row.ToContract();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new MarketSeriesConcurrencyException();
        }
        finally
        {
            context.Entry(row).State = EntityState.Detached;
        }
    }

    private Task<MarketSeriesRow?> FindRowAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken) =>
        context.Series.AsNoTracking().SingleOrDefaultAsync(row => row.ProviderCode == identity.Provider &&
            row.Instrument == identity.Instrument && row.IntervalSeconds == identity.IntervalSeconds, cancellationToken);

    private static MarketDataSeries MatchRegistration(MarketSeriesRow row, DateTimeOffset requestedStart)
    {
        if (row.RequestedStart != requestedStart)
            throw new InvalidOperationException("Market series is already registered with a different historical baseline.");
        return row.ToContract();
    }
}
