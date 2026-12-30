namespace CandleForge.Application.Contracts;

public enum ArchiveAvailability
{
    Available,
    Missing,
    NotYetPublished,
    // Requires independent authoritative evidence; HTTP absence alone cannot produce this outcome.
    ConfirmedNoTradingHistory
}
