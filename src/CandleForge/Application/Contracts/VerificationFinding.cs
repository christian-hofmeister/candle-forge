namespace CandleForge.Application.Contracts;

public sealed record VerificationFinding(
    string Kind, 
    DateTimeOffset Start, 
    DateTimeOffset End, 
    string Detail);

