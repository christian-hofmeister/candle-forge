using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

public sealed class SimulateStrategy(ISimulationStore store, TimeProvider timeProvider, ILogger<SimulateStrategy> logger)
{
    public async Task<Guid> ExecuteAsync(SimulationRequest request, CancellationToken cancellationToken)
    {
        request.Validate();
        if (request.Market.End > timeProvider.GetUtcNow())
            throw new ArgumentException("Simulation must use completed candles.");
        var snapshot = await store.StartAsync(request, timeProvider.GetUtcNow(), cancellationToken);
        logger.LogInformation("Simulation {RunId}: {Provider} {Instrument} {IntervalSeconds}s [{Start}, {End}), capital {Capital}",
            snapshot.RunId, request.Market.Provider, request.Market.Instrument, request.Market.IntervalSeconds, request.Market.Start, request.Market.End, request.InitialCapital);
        try
        {
            var expected = (request.Market.End - request.Market.Start).Ticks / (request.Market.IntervalSeconds * TimeSpan.TicksPerSecond);
            if (snapshot.Candles.Count != expected || snapshot.Candles.Count <= request.Parameters.LookbackBars ||
                snapshot.Candles[0].OpenTime != request.Market.Start ||
                snapshot.Candles[^1].OpenTime.AddSeconds(request.Market.IntervalSeconds) != request.Market.End)
                throw new InvalidDataException("Requested simulation range is incomplete or too short for the lookback.");
            var result = new SimulationEngine().Run(snapshot.Candles, request.Market.IntervalSeconds, request.InitialCapital,
                request.FeeRate, request.SlippageRate, request.CreateStrategy(), cancellationToken);
            await store.CompleteAsync(snapshot.RunId, result, timeProvider.GetUtcNow(), cancellationToken);
            logger.LogInformation("Simulation {RunId} completed: equity {Equity}, return {ReturnPercent}%, fees {Fees}, fills {Fills}",
                snapshot.RunId, result.FinalEquity, result.ReturnPercent, result.TotalFees, result.Fills.Count);
            return snapshot.RunId;
        }
        catch (Exception exception)
        {
            if (exception is InvalidDataException)
                logger.LogError("Simulation {RunId} requires a complete consecutive candle range longer than the lookback. Check imported coverage and gaps.", snapshot.RunId);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                await store.FailAsync(snapshot.RunId, exception is OperationCanceledException ? "Cancelled" : "Failed",
                    exception.GetType().Name, timeProvider.GetUtcNow(), cleanup.Token);
            }
            catch (Exception failure)
            {
                logger.LogError("Could not finalize simulation {RunId}: {ErrorType}. Its Running state requires review.", snapshot.RunId, failure.GetType().Name);
            }
            throw;
        }
    }
}
