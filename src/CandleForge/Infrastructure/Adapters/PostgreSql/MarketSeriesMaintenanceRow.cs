namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Represents a maintenance record for a market series, including operation details, timestamps, outcomes, and error information.
/// </summary>
/// <remarks>
/// This class is used internally by the PostgreSQL adapter to map maintenance records to the database.
/// </remarks>
internal sealed class MarketSeriesMaintenanceRow
{
    public int ProviderId { get; set; }
    public string Instrument { get; set; } = null!;
    public int IntervalSeconds { get; set; }
    public string Operation { get; set; } = null!;
    public Guid AttemptId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Outcome { get; set; } = null!;
    public int? ChildExitCode { get; set; }
    public DateTimeOffset? LastSuccessfulAt { get; set; }
    public DateTimeOffset? ScopeStart { get; set; }
    public DateTimeOffset? ScopeEnd { get; set; }
    public string? ErrorCode { get; set; }
    public string? ResultSummary { get; set; }
}
