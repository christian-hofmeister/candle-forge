using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using CandleForge.Domain;

namespace CandleForge.Application.UseCases;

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
        var full = CalculateBenchmark(data, 1m);
        var partial = CalculateBenchmark(data, 0.2m);
        return new(data, report, full.Equity)
        {
            BuyAndHoldMaxDrawdownPercent = full.Drawdown,
            TwentyPercentBuyAndHoldEquity = partial.Equity,
            TwentyPercentBuyAndHoldMaxDrawdownPercent = partial.Drawdown
        };
    }

    private static (decimal? Equity, decimal? Drawdown) CalculateBenchmark(TradeReportData data, decimal allocation)
    {
        if (data.BenchmarkOpen is not { } open || data.BenchmarkEntryTime is not { } entryTime)
            return (null, null);

        var budget = data.InitialCapital * allocation;
        var price = open * (1m + data.SlippageRate);
        var quantity = decimal.Round(budget / (price * (1m + data.FeeRate)), 18, MidpointRounding.ToZero);
        var spent = quantity * price * (1m + data.FeeRate);
        if (spent > budget) throw new InvalidDataException("Benchmark exceeds its capital allocation.");
        var cash = data.InitialCapital - spent;
        // Include initial capital so entry costs count as a loss even in a falling market.
        var peak = data.InitialCapital;
        var drawdown = 0m;
        foreach (var candle in data.Candles.Where(candle => candle.OpenTime >= entryTime))
        {
            var equity = cash + quantity * candle.Close;
            peak = Math.Max(peak, equity);
            drawdown = Math.Max(drawdown, (peak - equity) / peak * 100m);
        }
        return (cash + quantity * data.FinalClose, drawdown);
    }
}
