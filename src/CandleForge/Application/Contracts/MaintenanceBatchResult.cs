namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents the result of a maintenance batch, including details about the operation, timing, and outcomes of individual attempts.
/// </summary>
public sealed record MaintenanceBatchResult(Guid InvocationId, MaintenanceOperation Operation,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, MaintenanceRunWindow Window,
    int Selected, int Attempted, int Skipped, int RecoveredInterrupted, IReadOnlyList<MaintenanceAttemptResult> Attempts,
    bool OperationBusy, bool BudgetExpired, bool Cancelled, string? GlobalErrorCode)
{
    public int IncompleteAttempts => Attempted - Attempts.Count;
    public int Succeeded => Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.Succeeded);
    public int NoWork => Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.NoWork);
    public int Failed => Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.Failed);
    public int Unresolved => Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.Unresolved);
    public int Busy => Attempts.Count(item => item.Execution.ChildExitCode == 4);
    public int DeferredBeforeDispatch => Math.Max(0, Selected - Attempted - Skipped);
    public int Deferred => DeferredBeforeDispatch + Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.Deferred);
    public int CancelledAttempts => Attempts.Count(item => item.Execution.Outcome == MaintenanceOutcome.Cancelled);
    public int ExitCode => Cancelled ? 130 : GlobalErrorCode is not null || Failed > 0 ? 1 :
        OperationBusy || Busy > 0 ? 4 : BudgetExpired || Deferred > 0 || Unresolved > 0 ? 2 : 0;
}
