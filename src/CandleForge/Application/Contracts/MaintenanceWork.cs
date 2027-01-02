namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents a unit of maintenance work, including its invocation ID, operation, claim, run window, and optional scope.
/// </summary>
public sealed record MaintenanceWork(
    Guid InvocationId, 
    MaintenanceOperation Operation, 
    MaintenanceClaim Claim,
    MaintenanceRunWindow Window, 
    MaintenanceScope? Scope);
