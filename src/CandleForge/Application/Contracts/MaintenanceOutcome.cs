namespace CandleForge.Application.Contracts;

public enum MaintenanceOutcome
{
    Running,
    Succeeded,
    NoWork,
    Unresolved,
    Failed,
    Deferred,
    Cancelled,
    Interrupted
}
