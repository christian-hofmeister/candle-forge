namespace CandleForge.Application.Exceptions;

/// <summary>
/// Represents an exception thrown when a maintenance attempt cannot be durably persisted within its cleanup budget.
/// </summary>
public sealed class MaintenanceAttemptPersistenceException(Exception innerException)
    : InvalidOperationException("The maintenance outcome could not be durably finalized within its cleanup budget.", innerException);
