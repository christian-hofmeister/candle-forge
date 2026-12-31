using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

public sealed class ImportBinanceArchives(
    IArchivePlanner planner, 
    IArchiveDownloader downloader,
    IArchiveCandleParser parser, 
    IMarketWriterLock writerLock, 
    SourcePageAssembler assembler,
    TimeProvider timeProvider, 
    IOptions<ArchiveImportOptions> settings,
    IOptions<ArchivePersistenceOptions> persistence, 
    ILogger<ImportBinanceArchives> logger,
    RepairArchiveAnomalies? anomalyRepair = null)
{
    public async Task<ArchiveImportResult> ExecuteAsync(
        string instrument, 
        DateTimeOffset? start,
        DateTimeOffset? end, 
        CancellationToken cancellationToken)
    {
        var options = settings.Value;
        var batchSize = options.ParserBatchSize ?? Math.Min(persistence.Value.MaxCandlesPerPage, persistence.Value.MaxSourceBatchRecords);
        if (!options.IsValid() || !persistence.Value.IsValid() || batchSize > persistence.Value.MaxCandlesPerPage ||
            batchSize > persistence.Value.MaxSourceBatchRecords)
            throw new ArgumentException("Archive import/parser settings exceed persistence limits.");
        var now = timeProvider.GetUtcNow();
        var month = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
        var market = new ImportRequest(instrument, 60, start ?? options.StartUtc ?? month.AddMonths(-1),
            end ?? options.EndUtc ?? month, MarketProviders.BinanceSpot);
        if (market.End > cutoff) throw new ArgumentException("Archive range must contain completed UTC minutes only.");
        var plan = planner.Plan(market, now).Take(options.MaxArchives + 1).ToArray();
        if (plan.Length == 0) throw new InvalidDataException("Archive planner returned no sources for a nonempty range.");
        if (plan.Length > options.MaxArchives) throw new ArgumentException("Archive range exceeds ArchiveImport:MaxArchives; select a smaller range.");
        await using var lease = await writerLock.AcquireAsync(market, cancellationToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lease.OwnershipLost);
        var result = new ArchiveImportResult(0, 0, 0, 0, 0, 0);
        try
        {
            foreach (var request in plan)
            {
                linked.Token.ThrowIfCancellationRequested();
                logger.LogInformation("Archive import {Provider} {Instrument} {IntervalSeconds}s [{Start}, {End}) source {Source}",
                    market.Provider, market.Instrument, market.IntervalSeconds, request.Market.Start, request.Market.End, request.Origin);
                var download = await downloader.DownloadAsync(request, linked.Token);
                if (download.Availability != ArchiveAvailability.Available)
                {
                    logger.LogWarning("Unresolved archive {Source}: {Availability}; historical coverage remains unknown", request.Origin, download.Availability);
                    result = download.Availability == ArchiveAvailability.NotYetPublished
                        ? result with { UnpublishedArchives = result.UnpublishedArchives + 1 }
                        : result with { MissingArchives = result.MissingArchives + 1 };
                    continue;
                }
                await using var artifact = download.Artifact!;
                ImportWork? work = null;
                try
                {
                    work = await lease.Recovery.GetOrCreateAsync(request.Market, artifact.Source, linked.Token);
                    if (work.State == ImportWorkState.Completed)
                    {
                        result = result with { SkippedArchives = result.SkippedArchives + 1, MissingIntervals = result.MissingIntervals + work.MissingIntervals };
                        logger.LogInformation(
                            "Skipping completed work {RunId} source {Source} content {ContentSha256}; {Missing} audited missing intervals", 
                            work.RunId, 
                            artifact.Source.Origin, 
                            artifact.Source.ContentSha256, 
                            work.MissingIntervals
                            );
                        if (anomalyRepair is not null)
                            result = result with { RepairCandlesInserted = result.RepairCandlesInserted +
                                await anomalyRepair.ExecuteAsync(request.Market, lease, linked.Token) };
                        continue;
                    }
                    work = await lease.Recovery.TransitionAsync(work.RunId, work.Revision, ImportWorkState.Running, null, linked.Token);
                    var previousCount = work.CandleCount;
                    var batches = parser.ParseAsync(artifact.Content, artifact.Source.Origin, request.Market,
                        request.SourceStart, cutoff, batchSize, work.NextSourceRow, linked.Token);

                    var completed = await new PersistArchivePages(lease.Recovery, assembler)
                    .ExecuteAsync(
                        work, 
                        artifact.Source,
                        batches, 
                        linked.Token, 
                        progress => logger.LogInformation(
                            "Work {RunId} source {Source} content {ContentSha256}: committed source row {NextSourceRow}, time {NextPageStart}, revision {Revision}, candles {Candles}, missing {Missing}",
                            progress.RunId, 
                            artifact.Source.Origin, 
                            artifact.Source.ContentSha256, 
                            progress.NextSourceRow,
                            progress.NextPageStart, 
                            progress.Revision, 
                            progress.CandleCount, 
                            progress.MissingIntervals));

                    result = result with { 
                        ProcessedArchives = result.ProcessedArchives + 1,
                        CandlesCommitted = result.CandlesCommitted + completed.CandleCount - previousCount,
                        MissingIntervals = result.MissingIntervals + completed.MissingIntervals 
                    };
                    if (anomalyRepair is not null)
                        result = result with { RepairCandlesInserted = result.RepairCandlesInserted +
                            await anomalyRepair.ExecuteAsync(request.Market, lease, linked.Token) };
                }
                catch (Exception exception)
                {
                    if (work is not null)
                    {
                        // Commit acknowledgement can be lost: reload before recording failure.
                        // Cleanup remains bound to the owning session and has a fresh bounded token.
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        try
                        {
                            var current = await lease.Recovery.GetAsync(work.RunId, cleanup.Token);
                            if (current?.State == ImportWorkState.Running)
                                await lease.Recovery.TransitionAsync(current.RunId, current.Revision,
                                    cancellationToken.IsCancellationRequested ? ImportWorkState.Cancelled : ImportWorkState.Failed,
                                    cancellationToken.IsCancellationRequested ? null : "ArchiveImportFailure", cleanup.Token);
                        }
                        catch (Exception cleanupFailure)
                        {
                            logger.LogWarning("Could not record interrupted work {RunId}: {ErrorType}; reload before retry", work.RunId, cleanupFailure.GetType().Name);
                        }
                    }
                    if (lease.OwnershipLost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        throw new WriterLockLostException("Writer ownership was lost; restart from committed progress.", exception);
                    throw;
                }
            }
            linked.Token.ThrowIfCancellationRequested();
            if (anomalyRepair is not null)
                result = result with { ArchiveAnomalies = await lease.Recovery.ReadAnomalySummaryAsync(market, linked.Token) };
            return result;
        }
        catch (OperationCanceledException exception) when (lease.OwnershipLost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new WriterLockLostException("Writer ownership was lost; restart from committed progress.", exception);
        }
    }
}
