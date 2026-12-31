namespace CandleForge.Application.Ports;

public interface IRequestThrottle
{
    ValueTask<IRequestPermit> AcquireAsync(string policy, int cost, CancellationToken cancellationToken);
}
