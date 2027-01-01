namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents a maintenance run window, including the completed cutoff time and the daily start and end times.
/// </summary>
public sealed record MaintenanceRunWindow(DateTimeOffset CompletedCutoff, DateTimeOffset DailyStart, DateTimeOffset DailyEnd)
{
    /// <summary>
    /// Captures the current maintenance run window based on the specified time and verification interval.
    /// </summary>
    public static MaintenanceRunWindow Capture(DateTimeOffset now, int verifyMinutes)
    {
        var utc = now.ToUniversalTime();
        var cutoff = utc.AddTicks(-(utc.UtcTicks % TimeSpan.TicksPerMinute));
        var midnight = new DateTimeOffset(utc.Date, TimeSpan.Zero);
        return new(cutoff, midnight.AddMinutes(-verifyMinutes), midnight);
    }
    
    /// <summary>
    /// Determines the maintenance scope for the specified operation and requested start time.
    /// </summary>
    public MaintenanceScope? ScopeFor(MaintenanceOperation operation, DateTimeOffset requestedStart)
    {
        if (operation == MaintenanceOperation.Sync) return null;
        var end = operation == MaintenanceOperation.Status ? CompletedCutoff : DailyEnd;
        var start = operation == MaintenanceOperation.Status || requestedStart > DailyStart ? requestedStart : DailyStart;
        return start < end ? new(start, end) : null;
    }
}
