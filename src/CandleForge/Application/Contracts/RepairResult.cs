namespace CandleForge.Application.Contracts;

public sealed record RepairResult(Guid RunId, RepairCounts Counts, VerificationReport Verification)
{
    public int ExitCode => 
    Counts.Conflicts > 0 || 
    Counts.Unavailable > 0 || 
    Verification.ExitCode != 0 ? 2 : 0;
}
