namespace CandleForge.Application.Contracts;

public sealed record VerificationProvenance(
    string Origin, 
    string ContentSha256,
    DateTimeOffset Start, 
    DateTimeOffset End);

