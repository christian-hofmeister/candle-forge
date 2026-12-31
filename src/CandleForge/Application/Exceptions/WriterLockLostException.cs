namespace CandleForge.Application.Exceptions;

public sealed class WriterLockLostException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
