using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface ITradeReportReader
{
    Task<TradeReportData> ReadAsync(Guid runId, CancellationToken cancellationToken);
}
