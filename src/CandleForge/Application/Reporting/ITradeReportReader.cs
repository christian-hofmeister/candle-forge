namespace CandleForge.Application;

public interface ITradeReportReader
{
    Task<TradeReportData> ReadAsync(Guid runId, CancellationToken cancellationToken);
}
