namespace CandleForge.Application.Contracts;

public sealed record CoverageWindow(
    DateTimeOffset Start, 
    DateTimeOffset End, 
    string Evidence);

