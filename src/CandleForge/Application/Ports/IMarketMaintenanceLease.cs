namespace CandleForge.Application.Ports;

public interface IMarketMaintenanceLease : IAsyncDisposable
{
    IMarketMaintenanceStore Store { get; }
    CancellationToken OwnershipLost { get; }
}
