using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IArchiveDownloader
{
    Task<ArchiveDownloadResult> DownloadAsync(ArchiveDownloadRequest request, CancellationToken cancellationToken);
}
