using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;

namespace CandleForge.Application.UseCases;

public sealed class PersistArchivePages(IImportRecoveryStore store, SourcePageAssembler assembler)
{
    public async Task<ImportWork> ExecuteAsync(ImportWork work, ImportSource source, IAsyncEnumerable<ArchiveCandleBatch> batches,
        CancellationToken cancellationToken, Action<ImportWork>? progress = null)
    {
        if (work.Source != source)
            throw new InvalidOperationException("Committed progress belongs to a different source revision or checksum policy.");
        await foreach (var page in assembler.AssembleAsync(work, batches, cancellationToken))
        {
            work = await store.CommitPageAsync(work.RunId, work.Revision, page, cancellationToken);
            progress?.Invoke(work);
        }
        return work;
    }
}
