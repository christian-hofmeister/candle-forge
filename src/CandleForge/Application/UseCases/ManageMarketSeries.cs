using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;

namespace CandleForge.Application.UseCases;

/// <summary>
/// Use case for managing market series, including registration, listing, configuration, and disabling.
/// </summary>
public sealed class ManageMarketSeries(IMarketSeriesRegistry registry, IMarketSeriesOnboardingStore onboarding, TimeProvider clock)
{
    /// <summary>
    public async Task<MarketDataSeries> RegisterAsync(MarketSeriesIdentity identity, DateTimeOffset start,
        MarketSeriesCoverageEvidence? evidence, CancellationToken cancellationToken)
    {
        identity.ValidateBaseline(start);
        var now = clock.GetUtcNow();
        var cutoff = now.AddTicks(-(now.UtcTicks % TimeSpan.TicksPerMinute));
        if (start >= cutoff)
            throw new MarketSeriesOperationException("The historical baseline must precede the current completed-minute cutoff.");
        evidence?.Validate(start);
        if (evidence?.DocumentedUntil > cutoff)
            throw new MarketSeriesOperationException("Documented coverage must not extend past the completed-minute cutoff.");
        return await onboarding.RegisterWithCoverageAsync(identity, start, evidence, cancellationToken);
    }

    public Task<IReadOnlyList<MarketDataSeries>> ListAsync(CancellationToken cancellationToken) => registry.ListAsync(cancellationToken);

    public async Task<MarketDataSeries> ShowAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken) =>
        await registry.FindAsync(identity, cancellationToken) ?? throw new MarketSeriesOperationException("Market series is not registered. Use series add first.");

    public async Task<MarketDataSeries> ConfigureAsync(MarketSeriesIdentity identity, bool? sync, bool? verify,
        bool? repair, bool? status, CancellationToken cancellationToken)
    {
        if (sync is null && verify is null && repair is null && status is null)
            throw new ArgumentException("Specify at least one operation setting.");
        var series = await ShowAsync(identity, cancellationToken);
        var operations = series.Operations with
        {
            Sync = sync ?? series.Operations.Sync,
            Verify = verify ?? series.Operations.Verify,
            Repair = repair ?? series.Operations.Repair,
            Status = status ?? series.Operations.Status
        };
        return await registry.UpdateAsync(series with { Operations = operations }, cancellationToken);
    }

    public async Task<MarketDataSeries> DisableAsync(MarketSeriesIdentity identity, CancellationToken cancellationToken)
    {
        var series = await ShowAsync(identity, cancellationToken);
        return await registry.UpdateAsync(series with { Enabled = false }, cancellationToken);
    }
}
