using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

public sealed class RepairArchiveAnomalies(RepairHistoricalData repair, ILogger<RepairArchiveAnomalies> logger)
{
    public async Task<long> ExecuteAsync(ImportRequest market, IMarketWriterLease lease, CancellationToken token)
    {
        await lease.Recovery.CompleteAnomalyAttemptAsync(market, null, false, token, reconcileOnly: true);
        DateTimeOffset? after = null;
        long inserted = 0;
        while (true)
        {
            var intervals = await lease.Recovery.ReadAnomalyIntervalsAsync(market, after, token);
            if (intervals.Count == 0) return inserted;
            foreach (var range in ContiguousRanges(intervals))
            {
                var request = new ImportRequest(market.Instrument, market.IntervalSeconds, range.Start, range.End, market.Provider);
                RepairResult result;
                try
                {
                    result = await repair.ExecuteUnderLeaseAsync(request, false, lease, token, anomalyRepair: true);
                }
                catch (ArchiveRepairFetchException exception)
                {
                    await lease.Recovery.CompleteAnomalyAttemptAsync(request, null, true, token);
                    logger.LogWarning("Archive anomaly repair [{Start}, {End}) failed ({ErrorType}); intervals remain retryable.",
                        range.Start, range.End, exception.InnerException?.GetType().Name ?? exception.GetType().Name);
                    continue;
                }
                await lease.Recovery.CompleteAnomalyAttemptAsync(request, result.RunId, false, token);
                inserted += result.Counts.Inserted;
            }
            after = intervals[^1];
        }
    }

    internal static IEnumerable<(DateTimeOffset Start, DateTimeOffset End)> ContiguousRanges(IReadOnlyList<DateTimeOffset> intervals)
    {
        for (var index = 0; index < intervals.Count;)
        {
            var start = intervals[index++];
            var end = start.AddMinutes(1);
            while (index < intervals.Count && intervals[index] == end && (end - start).TotalMinutes < 1000)
            {
                end = end.AddMinutes(1);
                index++;
            }
            yield return (start, end);
        }
    }
}
