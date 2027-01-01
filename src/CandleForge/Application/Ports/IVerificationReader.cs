using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IVerificationReader
{
    Task<IVerificationSnapshot> OpenAsync(
        ImportRequest market, 
        CancellationToken cancellationToken);
}

public interface IVerificationSnapshot : IAsyncDisposable
{
    MarketCoverage? Coverage { get; }
    bool UniqueIdentityEnforced { get; }
    long ProvenanceConflicts { get; }
    long OmittedProvenance { get; }
    IReadOnlyList<VerificationProvenance> Provenance { get; }
    ArchiveAnomalySummary ArchiveAnomalies => ArchiveAnomalySummary.Empty;
    Task<IReadOnlyList<VerificationRow>> ReadPageAsync(DateTimeOffset start, int limit, CancellationToken cancellationToken);
    Task<VerificationExecution?> CompleteAsync(DateTimeOffset verifiedAt, CancellationToken cancellationToken) =>
        Task.FromResult<VerificationExecution?>(null);
}

