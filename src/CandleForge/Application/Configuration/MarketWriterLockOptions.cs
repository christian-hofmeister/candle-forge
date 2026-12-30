namespace CandleForge.Application.Configuration;

public sealed class MarketWriterLockOptions
{
    public TimeSpan AcquireTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(200);
    public bool IsValid() => AcquireTimeout > TimeSpan.Zero && AcquireTimeout <= TimeSpan.FromMinutes(5) &&
        PollInterval > TimeSpan.Zero && PollInterval <= AcquireTimeout;
}
