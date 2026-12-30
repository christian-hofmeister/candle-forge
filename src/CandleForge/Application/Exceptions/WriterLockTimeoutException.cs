namespace CandleForge.Application.Exceptions;

public sealed class WriterLockTimeoutException(string message) : TimeoutException(message);
