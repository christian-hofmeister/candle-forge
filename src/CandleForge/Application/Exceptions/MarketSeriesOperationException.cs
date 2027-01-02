namespace CandleForge.Application.Exceptions;

/// <summary>Actionable, non-sensitive series lifecycle diagnostics suitable for CLI output.</summary>
public sealed class MarketSeriesOperationException(string message, int exitCode = 1) : InvalidOperationException(message)
{
    public int ExitCode { get; } = exitCode;
}
