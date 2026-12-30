namespace CandleForge.Application.Contracts;

public sealed record SyncProgress(DateTimeOffset Start, DateTimeOffset Cursor, long Revision);
