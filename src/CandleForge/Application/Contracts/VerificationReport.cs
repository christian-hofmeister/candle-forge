namespace CandleForge.Application.Contracts;

public sealed record VerificationReport(
    DateTimeOffset VerifiedAt, 
    ImportRequest Market,
    MarketCoverage? Coverage, 
    bool UniqueIdentityEnforced, 
    long Actual, 
    long Expected,
    long Missing, 
    long Invalid, 
    long UnknownIntervals, 
    long ExcludedIntervals, 
    long Unexpected,
    long ProvenanceConflicts, 
    IReadOnlyList<VerificationProvenance> Provenance, 
    long OmittedProvenance,
    IReadOnlyList<VerificationFinding> Findings, 
    long OmittedFindings)
{
    public ArchiveAnomalySummary ArchiveAnomalies { get; init; } = ArchiveAnomalySummary.Empty;
    public VerificationExecution? Execution { get; init; }
    public string SourceDuplicateAssessment => "Not retained by source ingestion; stored identity duplicates are assessed separately.";
    public int ExitCode => Missing != 0 || Invalid != 0 || ProvenanceConflicts != 0 ||
        Unexpected != 0 || UnknownIntervals != 0 || !UniqueIdentityEnforced || ArchiveAnomalies.UnresolvedIntervals > 0 ? 2 : 0;
}


