namespace CandleForge.Application.Exceptions;

internal sealed class ArchiveRepairFetchException(Exception cause)
    : Exception("Automatic archive anomaly repair could not obtain a valid REST page.", cause);
