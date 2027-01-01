namespace CandleForge.Application.Exceptions;

public sealed class MaintenanceAttemptConcurrencyException() : InvalidOperationException("The persisted maintenance attempt no longer matches the claimed attempt.");
