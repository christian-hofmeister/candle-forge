using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;
    /// <summary>
    /// Represents a lock for acquiring exclusive access to a market maintenance operation.
    /// </summary>
public interface IMarketMaintenanceOperationLock
{
    /// <summary>
    /// Attempts to acquire an exclusive lock for the specified maintenance operation.
    /// </summary>
    /// <param name="operation">The maintenance operation to lock.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task representing the asynchronous operation, containing the acquired lease if successful, or null if the acquisition timed out.
    /// </returns>
    Task<IMarketMaintenanceLease?> TryAcquireAsync(
        MaintenanceOperation operation, 
        CancellationToken cancellationToken);
}
