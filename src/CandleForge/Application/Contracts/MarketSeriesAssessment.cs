namespace CandleForge.Application.Contracts;

public sealed record MarketSeriesAssessment(
    MarketDataSeries Series, 
    MarketStatusReport Report, 
    bool Accepted, 
    string? Reason)
{
    public int ExitCode => Accepted ? 0 : 2;
}
