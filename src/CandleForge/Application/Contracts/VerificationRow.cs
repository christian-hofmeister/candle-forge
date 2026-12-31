namespace CandleForge.Application.Contracts;

public sealed record VerificationRow(
    DateTimeOffset OpenTime, 
    long Copies, 
    bool ValuesValid);

