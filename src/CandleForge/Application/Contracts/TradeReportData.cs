using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record TradeReportData(Guid RunId, string Instrument, string Provider, string Strategy, string StrategyVersion,
    DateTimeOffset Start, DateTimeOffset End, decimal InitialCapital, decimal FinalEquity, decimal FinalQuantity,
    decimal TotalFees, decimal MaxDrawdownPercent, decimal FeeRate, decimal SlippageRate, decimal FinalClose,
    DateTimeOffset? BenchmarkEntryTime, decimal? BenchmarkOpen, IReadOnlyList<TradeFill> Fills)
{
    public int IntervalSeconds { get; init; }
    public IReadOnlyList<Candle> Candles { get; init; } = [];
}
