namespace CandleForge.Infrastructure.Adapters.PostgreSql;


/// <summary>
/// Represents a market series provider, including its unique identifier and code.
/// </summary>
/// <remarks>
/// This class is used internally by the PostgreSQL adapter to map market series providers to the database.
/// </remarks>
internal sealed class MarketSeriesProviderRow
{
    public int Id { get; set; }
    public string Code { get; set; } = null!;
}
