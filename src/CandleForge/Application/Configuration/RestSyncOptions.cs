namespace CandleForge.Application.Configuration;

public sealed class RestSyncOptions
{
    public DateTimeOffset? BootstrapStart { get; set; }
    public int OverlapMinutes { get; set; } = 5;
    public int PageMinutes { get; set; } = 1000;
    public int MaxAttempts { get; set; } = 4;
    public bool IsValid() => OverlapMinutes is >= 0 and <= 1440 && PageMinutes is >= 1 and <= 1000 &&
        MaxAttempts is >= 1 and <= 10 && (BootstrapStart is null ||
        BootstrapStart.Value >= DateTimeOffset.UnixEpoch && BootstrapStart.Value.Offset == TimeSpan.Zero &&
        BootstrapStart.Value.Ticks % TimeSpan.TicksPerMinute == 0);
}
