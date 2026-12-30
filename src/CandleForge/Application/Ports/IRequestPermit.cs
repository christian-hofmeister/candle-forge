using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

public interface IRequestPermit : IAsyncDisposable
{
    Task ReportAsync(ThrottleFeedback feedback, CancellationToken cancellationToken);
}
