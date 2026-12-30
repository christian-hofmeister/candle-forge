namespace CandleForge.Infrastructure.Adapters.Binance;

public sealed class BinanceArchiveDownloadOptions
{
    public string TemporaryDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "candle-forge-archives");
    public long MaxArchiveBytes { get; set; } = 256L * 1024 * 1024;
    public long MaxStorageBytes { get; set; } = 512L * 1024 * 1024;
    public int MaxAttempts { get; set; } = 4;
    public TimeSpan BaseRetryDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromMinutes(2);
    public bool AllowUnavailableChecksum { get; set; }

    public bool IsValid() => !string.IsNullOrWhiteSpace(TemporaryDirectory) && Path.IsPathFullyQualified(TemporaryDirectory) &&
        MaxArchiveBytes > 0 && MaxStorageBytes >= MaxArchiveBytes && MaxAttempts is >= 1 and <= 10 &&
        BaseRetryDelay >= TimeSpan.Zero && BaseRetryDelay <= MaxRetryDelay &&
        MaxRetryDelay >= TimeSpan.Zero && MaxRetryDelay <= TimeSpan.FromMinutes(5) &&
        AttemptTimeout > TimeSpan.Zero && AttemptTimeout <= TimeSpan.FromMinutes(30);
}
