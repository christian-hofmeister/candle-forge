namespace CandleForge.Application.Contracts;

public sealed record RepairCounts(
    long Inserted, 
    long Replaced, 
    long Unchanged, 
    long Conflicts, 
    long Unavailable, 
    long Excluded);
