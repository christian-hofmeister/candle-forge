namespace CandleForge.Application.Contracts;

public sealed record MaintenanceExecutionResult(
    MaintenanceOutcome Outcome, 
    int? ChildExitCode = null,
    MaintenanceScope? Scope = null, 
    MaintenanceResultSummary? Summary = null, 
    string? ErrorCode = null);
