using CandleForge.Domain;
using Xunit;

namespace CandleForge.Tests;

public sealed class TradeExcursionTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IncludesEntryCandleButExcludesExitCandleExtremes()
    {
        var calculator = new TradeExcursionCalculator([
            new(Start, 100, 110, 90, 105, 1),
            new(Start.AddHours(1), 105, 500, 1, 200, 1)], 3600);
        var result = calculator.Calculate(Start, Start.AddHours(1), 100, 2, 105);
        Assert.Equal(20, result.FavorableAmount);
        Assert.Equal(10, result.FavorablePercent);
        Assert.Equal(-20, result.AdverseAmount);
        Assert.Equal(-10, result.AdversePercent);
    }

    [Fact]
    public void IncludesActualExitGapWithoutReadingItsLaterCandle()
    {
        var calculator = new TradeExcursionCalculator([new(Start, 100, 110, 90, 105, 1)], 3600);
        Assert.Equal(40, calculator.Calculate(Start, Start.AddHours(1), 100, 2, 120).FavorableAmount);
        Assert.Equal(-40, calculator.Calculate(Start, Start.AddHours(1), 100, 2, 80).AdverseAmount);
    }

    [Fact]
    public void OpenPositionUsesAllCompletedCandlesAndAmountsScaleWithQuantity()
    {
        var calculator = new TradeExcursionCalculator([
            new(Start, 100, 110, 95, 105, 1), new(Start.AddHours(1), 105, 120, 80, 100, 1)], 3600);
        var result = calculator.Calculate(Start, Start.AddHours(2), 100, 3);
        Assert.Equal(60, result.FavorableAmount);
        Assert.Equal(-60, result.AdverseAmount);
        Assert.Equal(20, result.FavorablePercent);
    }

    [Fact]
    public void UsesExecutedEntryPriceAndClampsExcursionSigns()
    {
        var calculator = new TradeExcursionCalculator([new(Start, 100, 100, 100, 100, 1)], 3600);
        var result = calculator.Calculate(Start, Start.AddHours(1), 101, 2);
        Assert.Equal(0, result.FavorableAmount);
        Assert.Equal(-2, result.AdverseAmount);
    }

    [Fact]
    public void RejectsMissingOrUnalignedObservationWindows()
    {
        var calculator = new TradeExcursionCalculator([new(Start, 100, 110, 90, 100, 1)], 3600);
        Assert.Throws<InvalidDataException>(() => calculator.Calculate(Start, Start.AddHours(2), 100, 1));
        Assert.Throws<InvalidDataException>(() => calculator.Calculate(Start, Start.AddMinutes(30), 100, 1));
    }
}
