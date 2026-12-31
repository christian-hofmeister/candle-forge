namespace CandleForge.Application.Contracts;

public sealed record ArchiveRejectedRecord(long SourceRow, DateTimeOffset OpenTime, DateTimeOffset CloseTime,
    string RawRecord, string Reason);
