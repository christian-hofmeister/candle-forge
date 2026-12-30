using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

public sealed class RepairHistoricalData(IMarketWriterLock writer, IRestCandleSource source,
    VerifyHistoricalData verify, TimeProvider clock, ILogger<RepairHistoricalData> logger)
{
    public async Task<RepairResult> ExecuteAsync(ImportRequest market, bool replaceInvalid, CancellationToken cancellationToken)
    {
        if (market.Provider != MarketProviders.BinanceSpot || market.IntervalSeconds != 60 ||
            market.Start < DateTimeOffset.UnixEpoch || (market.End - market.Start).TotalMinutes > 1000)
            throw new ArgumentException("Repair requires a Binance Spot one-minute range of at most 1000 minutes.");
        var cutoff = clock.GetUtcNow();
        cutoff = cutoff.AddTicks(-(cutoff.UtcTicks % TimeSpan.TicksPerMinute));
        if (market.End > cutoff) throw new ArgumentException("Repair requires completed candles.");

        await using var lease = await writer.AcquireAsync(market, cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.OwnershipLost);
        var token = linked.Token;
        var before = await verify.ExecuteAsync(market, token);
        var excluded = new HashSet<DateTimeOffset>();
        if (before.Coverage is { } coverage)
        {
            for (var t = market.Start; t < market.End; t = t.AddMinutes(1))
                if (t < coverage.ListedAt || coverage.DelistedAt is { } end && t >= end ||
                    t < coverage.DocumentedUntil && coverage.Exceptions.Any(x => t >= x.Start && t < x.End))
                    excluded.Add(t);
        }
        var response = await source.FetchAsync(market, token);
        response.Validate(market, new SyncProgress(market.Start, market.Start, 0));
        var runId = Guid.NewGuid();
        var counts = await lease.Repair.ApplyAsync(market, runId, response, replaceInvalid, excluded, token);
        var after = await verify.ExecuteAsync(market, token);
        logger.LogInformation("Repair {RunId} {Provider} {Instrument} [{Start}, {End}) inserted {Inserted}, replaced {Replaced}, conflicts {Conflicts}, unavailable {Unavailable}",
            runId, market.Provider, market.Instrument, market.Start, market.End, counts.Inserted, counts.Replaced, counts.Conflicts, counts.Unavailable);
        return new(runId, counts, after);
    }
}
