using System.Globalization;
using System.Text;
using CandleForge.Application.Contracts;

namespace CandleForge;

public static class TradeReportFormatter
{
    public static string Format(SimulationTradeReport report)
    {
        var run = report.Run;
        var trades = report.Trades;
        var text = new StringBuilder();
        text.AppendLine($"Trade report: {run.RunId}");
        text.AppendLine($"Market: {run.Provider} {run.Instrument}; strategy: {run.Strategy} v{run.StrategyVersion}");
        text.AppendLine($"Range (UTC): {Time(run.Start)} to {Time(run.End)} (exclusive)");
        text.AppendLine("Amounts are in the instrument's quote currency; quantities are in its base currency.");
        text.AppendLine($"Capital: {Money(run.InitialCapital)}; final equity: {Money(run.FinalEquity)}; return: {Number(report.ReturnPercent)}%");
        text.AppendLine($"Realized P&L: {Money(trades.RealizedProfit)}; unrealized P&L after entry fees: {Money(trades.UnrealizedProfit)}");
        text.AppendLine($"Fees: {Money(trades.TotalFees)}; maximum close-to-close drawdown: {Number(run.MaxDrawdownPercent)}%");
        text.AppendLine($"Closed FIFO matches: {trades.ClosedTrades.Count}; wins: {trades.Wins}; losses: {trades.Losses}; breakeven: {trades.Breakeven}");
        text.AppendLine($"Lot win rate: {Number(trades.WinRatePercent)}%; average net P&L per match: {Number(trades.AverageNetProfit)}");
        var closedPhases = trades.Phases.Where(phase => phase.IsClosed).ToArray();
        var phaseWinRate = closedPhases.Length == 0 ? (decimal?)null : closedPhases.Count(phase => phase.Profit > 0) * 100m / closedPhases.Length;
        text.AppendLine($"Closed position phases: {closedPhases.Length}; phase win rate: {Number(phaseWinRate)}%; scale-in fills: {trades.Phases.Sum(phase => phase.Entries.Count - 1)}");
        text.AppendLine();
        text.AppendLine("POSITION PHASES (initial entry plus scale-ins until flat; net P&L includes all fees)");
        foreach (var phase in trades.Phases)
        {
            text.AppendLine($"Phase {phase.Number}: {Time(phase.EntryTime)} -> {(phase.ExitTime is { } exit ? Time(exit) : "OPEN")}; entries {phase.Entries.Count}; average entry {Money(phase.AverageEntryPrice)}; cost/unit incl. buy fees {Money(phase.AverageCost)}; total invested {Money(phase.EntryCost)}; net P&L {Money(phase.Profit)}");
            foreach (var entry in phase.Entries)
                text.AppendLine($"  Buy {Time(entry.Time)}: quantity {Quantity(entry.Quantity)} at {Money(entry.Price)}, fee {Money(entry.Fee)}, reason {entry.DecisionReason}");
        }
        text.AppendLine();
        text.AppendLine("CLOSED TRADES / FIFO LOT MATCHES (UTC; each entry lot is evaluated separately)");
        text.AppendLine("Entry | Exit | Hours | Quantity | Buy price | Sell price | Fees | Gross P&L | Net P&L | Net return | MFE amount (%) | MAE amount (%) | Reasons");
        foreach (var trade in trades.ClosedTrades)
            text.AppendLine($"{Time(trade.EntryTime)} | {Time(trade.ExitTime)} | {Number((decimal)trade.HoldingPeriod.TotalHours)} | {Quantity(trade.Quantity)} | {Money(trade.EntryPrice)} | {Money(trade.ExitPrice)} | {Money(trade.EntryFee + trade.ExitFee)} | {Money(trade.GrossProfit)} | {Money(trade.NetProfit)} | {Number(trade.ReturnPercent)}% | {Excursion(trade.Excursion)} | {trade.EntryReason} -> {trade.ExitReason}");
        if (trades.ClosedTrades.Count == 0) text.AppendLine("No closed trades. Win rate and average trade profit are N/A.");
        text.AppendLine();
        text.AppendLine("OPEN POSITIONS (not included in closed-trade win rate)");
        foreach (var trade in trades.OpenTrades)
            text.AppendLine($"{Time(trade.EntryTime)} | quantity {Quantity(trade.Quantity)} | entry {Money(trade.EntryPrice)} | entry fee {Money(trade.EntryFee)} | final mark {Money(trade.MarkPrice)} | unrealized P&L {Money(trade.UnrealizedProfit)} | MFE/MAE {Excursion(trade.Excursion)} | {trade.EntryReason}");
        if (trades.OpenTrades.Count == 0) text.AppendLine("No open positions.");
        text.AppendLine();
        text.AppendLine("MFE/MAE are gross long-position excursions relative to the executed entry price, before fees and hypothetical exit costs. MAE is non-positive.");
        text.AppendLine("Entry candle included; exit candle high/low excluded; executed exit included. Candle data does not reveal the order of intrabar extremes.");
        text.AppendLine(report.BuyAndHoldEquity is { } baseline
            ? $"Buy-and-hold from first eligible open {Time(run.BenchmarkEntryTime!.Value)}: equity {Money(baseline)}; return {Number(report.BuyAndHoldReturnPercent)}%"
            : "Buy-and-hold: N/A (no open after strategy warm-up).");
        text.AppendLine("Benchmark invests 100% after warm-up with the same entry fee/slippage; both portfolios use the final close without hypothetical exit fees.");
        text.AppendLine($"Buy-and-hold maximum close-to-close drawdown: {Number(report.BuyAndHoldMaxDrawdownPercent)}%");
        text.AppendLine(report.TwentyPercentBuyAndHoldEquity is { } partialBaseline
            ? $"20% buy-and-hold / 80% cash: equity {Money(partialBaseline)}; return {Number(report.TwentyPercentBuyAndHoldReturnPercent)}%; maximum close-to-close drawdown {Number(report.TwentyPercentBuyAndHoldMaxDrawdownPercent)}%"
            : "20% buy-and-hold / 80% cash: N/A (no open after strategy warm-up).");
        text.AppendLine("The 20% benchmark buys once at the same benchmark open, retains uninvested cash without interest, and never rebalances. Drawdowns use snapshot closes and initial capital as the initial peak.");
        text.AppendLine("This compares different market exposure; it does not establish whether individual decisions were good or predict future results.");
        return text.ToString();
    }

    private static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private static string Excursion(CandleForge.Domain.TradeExcursion? value) => value is null ? "N/A | N/A"
        : $"{Money(value.FavorableAmount)} ({Number(value.FavorablePercent)}%) | {Money(value.AdverseAmount)} ({Number(value.AdversePercent)}%)";
    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);
    private static string Quantity(decimal value) => value.ToString("0.##################", CultureInfo.InvariantCulture);
    private static string Number(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "N/A";
}
