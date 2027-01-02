namespace CandleForge.Application.Contracts;

/// <summary>Compact counters only; detailed reports remain in existing data stores or logs.</summary>
public sealed record MaintenanceResultSummary
{
    public long? Pages { get; init; }
    public long? Actual { get; init; }
    public long? Expected { get; init; }
    public long? Missing { get; init; }
    public long? Invalid { get; init; }
    public long? UnknownIntervals { get; init; }
    public long? ExcludedIntervals { get; init; }
    public long? Unexpected { get; init; }
    public long? ProvenanceConflicts { get; init; }
    public long? UnresolvedArchiveIntervals { get; init; }
    public long? Inserted { get; init; }
    public long? Replaced { get; init; }
    public long? Conflicts { get; init; }
    public long? Unavailable { get; init; }
    public long? ScannedMonths { get; init; }
    public long? ReusedMonths { get; init; }
    public long? InvalidatedMonths { get; init; }
}
