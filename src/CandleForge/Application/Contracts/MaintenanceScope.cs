namespace CandleForge.Application.Contracts;

/// <summary>
/// Represents a maintenance scope with a start and end time, ensuring it is a nonempty, minute-aligned UTC range.
/// </summary>
public sealed record MaintenanceScope
{
    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MaintenanceScope"/> class with the specified start and end times.
    /// </summary>
    /// <param name="start">The start time of the maintenance scope, must be UTC and minute-aligned.</param>
    /// <param name="end">The end time of the maintenance scope, must be UTC and minute-aligned.</param>

    /// <exception cref="ArgumentException">Thrown if the start or end times are not UTC, not minute-aligned, or if the start is not before the end.</exception>
    public MaintenanceScope(DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero || start >= end ||
            start.Ticks % TimeSpan.TicksPerMinute != 0 || end.Ticks % TimeSpan.TicksPerMinute != 0)
            throw new ArgumentException("Maintenance scope must be a nonempty, minute-aligned UTC range.");
        Start = start;
        End = end;
    }
}
