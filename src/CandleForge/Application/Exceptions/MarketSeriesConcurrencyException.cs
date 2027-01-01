namespace CandleForge.Application.Exceptions;


/// <summary>
/// Represents an exception thrown when a market series configuration changes concurrently.
/// </summary>
public sealed class MarketSeriesConcurrencyException() : InvalidOperationException("Market series configuration changed. Reload the current state and retry.");
