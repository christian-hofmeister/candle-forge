namespace CandleForge.Application.Exceptions;

public sealed class MaintenanceLeaseLostException() : InvalidOperationException("The maintenance operation lease was lost. Retry using the persisted attempt and market progress.");
