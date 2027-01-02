using CandleForge.Application.Contracts;

namespace CandleForge.Application.Ports;

/// <summary>Invokes a single established market-data operation outside metadata transactions.</summary>
public interface IMarketMaintenanceExecutor
{
    /// <summary>
    /// Executes the specified maintenance work asynchronously.
    /// </summary>
    /// <param name="work">The maintenance work to execute.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation, containing the result of the maintenance execution.</returns>
    Task<MaintenanceExecutionResult> ExecuteAsync(MaintenanceWork work, CancellationToken cancellationToken);
}
