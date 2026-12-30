using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IArchiveCandleParser
{
    IAsyncEnumerable<ArchiveCandleBatch> ParseAsync(Stream stream, string source, ImportRequest market,
        DateTimeOffset sourceStart, DateTimeOffset completedThrough, int batchSize, long resumeSourceRow,
        CancellationToken cancellationToken);
}
