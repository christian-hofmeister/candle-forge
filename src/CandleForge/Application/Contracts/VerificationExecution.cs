namespace CandleForge.Application.Contracts;

public sealed record VerificationRunScope(DateTimeOffset VerifiedAt, DateTimeOffset Start, DateTimeOffset End);

public sealed record VerificationExecution(
    string Mode,
    int ScannedMonths,
    int ReusedMonths,
    int InvalidatedMonths,
    VerificationRunScope? LastFullVerification,
    VerificationRunScope? LastIncrementalVerification);
