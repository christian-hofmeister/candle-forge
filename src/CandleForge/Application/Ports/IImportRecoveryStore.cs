using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IImportRecoveryStore
{
    Task<ImportWork> GetOrCreateAsync(ImportRequest market, ImportSource source, CancellationToken cancellationToken);
    Task<ImportWork?> GetAsync(Guid runId, CancellationToken cancellationToken);
    Task<ImportWork> TransitionAsync(Guid runId, long expectedRevision, ImportWorkState target,
        string? errorCode, CancellationToken cancellationToken);

    // No standalone checkpoint setter: data, page provenance and progress share one transaction.
    Task<ImportWork> CommitPageAsync(Guid runId, long expectedRevision, SourceImportPage page,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DateTimeOffset>> ReadAnomalyIntervalsAsync(ImportRequest market, DateTimeOffset? after,
        CancellationToken cancellationToken) => throw new NotSupportedException();

    Task CompleteAnomalyAttemptAsync(ImportRequest market, Guid? repairRunId, bool failed,
        CancellationToken cancellationToken, bool reconcileOnly = false) => throw new NotSupportedException();

    Task<ArchiveAnomalySummary> ReadAnomalySummaryAsync(ImportRequest market, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
