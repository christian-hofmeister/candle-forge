using CandleForge.Application.Contracts;
using CandleForge.Domain;

namespace CandleForge.Application.Ports;

public interface ISimulationStore
{
    Task<SimulationSnapshot> StartAsync(SimulationRequest request, DateTimeOffset now, CancellationToken cancellationToken);
    Task CompleteAsync(Guid runId, SimulationResult result, DateTimeOffset now, CancellationToken cancellationToken);
    Task FailAsync(Guid runId, string status, string errorCode, DateTimeOffset now, CancellationToken cancellationToken);
}
