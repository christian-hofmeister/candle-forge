using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IArchivePlanner
{
    IEnumerable<ArchiveDownloadRequest> Plan(ImportRequest request, DateTimeOffset asOf);
}
