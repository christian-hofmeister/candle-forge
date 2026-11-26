using CandleForge.Domain;

namespace CandleForge.Application;

public sealed class BuildTradeReport(ITradeReportReader reader)
{
    public async Task<SimulationTradeReport> ExecuteAsync(Guid runId, CancellationToken cancellationToken)
    {
        var data = await reader.ReadAsync(runId, cancellationToken);
        var report = new TradeReportCalculator().Calculate(data.Fills, data.FinalClose);
        if (report.ClosedTrades.Count > 0 || report.OpenTrades.Count > 0)
        {
            var excursions = new TradeExcursionCalculator(data.Candles, data.IntervalSeconds);
            report = new(
                report.ClosedTrades.Select(trade => trade with
                {
                    Excursion = excursions.Calculate(trade.EntryTime, trade.ExitTime, trade.EntryPrice, trade.Quantity, trade.ExitPrice)
                }).ToArray(),
                report.OpenTrades.Select(trade => trade with
                {
                    Excursion = excursions.Calculate(trade.EntryTime, data.End, trade.EntryPrice, trade.Quantity)
                }).ToArray());
        }
        report = report with { Phases = new PositionPhaseCalculator().Calculate(data.Fills, data.FinalClose) };
        if (Math.Abs(report.Phases.Sum(phase => phase.Profit) - report.RealizedProfit - report.UnrealizedProfit) > 0.00000001m ||
            Math.Abs(report.TotalFees - data.TotalFees) > 0.00000001m ||
            Math.Abs(report.RealizedProfit + report.UnrealizedProfit - (data.FinalEquity - data.InitialCapital)) > 0.00000001m ||
            Math.Abs(report.OpenTrades.Sum(trade => trade.Quantity) - data.FinalQuantity) > 0.000000000001m)
            throw new InvalidDataException("Trade report does not reconcile with persisted simulation results.");
        decimal? baseline = null;
        if (data.BenchmarkOpen is { } open)
        {
            var price = open * (1m + data.SlippageRate);
            var quantity = decimal.Round(data.InitialCapital / (price * (1m + data.FeeRate)), 18, MidpointRounding.ToZero);
            var spent = quantity * price * (1m + data.FeeRate);
            if (spent > data.InitialCapital) throw new InvalidDataException("Benchmark exceeds its capital allocation.");
            baseline = data.InitialCapital - spent + quantity * data.FinalClose;
        }
        return new(data, report, baseline);
    }
}
