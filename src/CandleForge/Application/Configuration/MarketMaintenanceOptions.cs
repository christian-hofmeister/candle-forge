using CandleForge.Application.Contracts;

namespace CandleForge.Application.Configuration;


/// <summary>
/// Represents the market maintenance options, including budgets for different maintenance operations and related timeouts.
/// </summary>
public sealed class MarketMaintenanceOptions
{
    public MaintenanceBudget Sync { get; set; } = new() { Job = TimeSpan.FromMinutes(4), PerSeries = TimeSpan.FromMinutes(1) };
    public MaintenanceBudget Verify { get; set; } = new() { Job = TimeSpan.FromMinutes(12), PerSeries = TimeSpan.FromMinutes(2) };
    public MaintenanceBudget Repair { get; set; } = new() { Job = TimeSpan.FromMinutes(25), PerSeries = TimeSpan.FromMinutes(5) };
    public MaintenanceBudget Status { get; set; } = new() { Job = TimeSpan.FromMinutes(50), PerSeries = TimeSpan.FromMinutes(10) };
    public TimeSpan OperationLockTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan OperationLockPollInterval { get; set; } = TimeSpan.FromMilliseconds(200);
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan CleanupTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public int VerifyMinutes { get; set; } = 1440;

    /// <summary>
    /// Retrieves the maintenance budget for the specified operation.
    /// </summary>
    /// <param name="operation">The maintenance operation.</param>
    /// <returns>The corresponding maintenance budget.</returns>
    public MaintenanceBudget BudgetFor(MaintenanceOperation operation) => operation switch
    {
        MaintenanceOperation.Sync => Sync,
        MaintenanceOperation.Verify => Verify,
        MaintenanceOperation.Repair => Repair,
        MaintenanceOperation.Status => Status,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    /// <summary>
    /// Validates the market maintenance options.
    /// </summary>
    /// <returns>True if the configuration is valid; otherwise, false.</returns>
    public bool IsValid() => VerifyMinutes is >= 1 and <= 10080 &&
        CleanupTimeout > TimeSpan.Zero && CleanupTimeout <= TimeSpan.FromSeconds(10) &&
        OperationLockTimeout > TimeSpan.Zero && OperationLockTimeout <= TimeSpan.FromSeconds(30) &&
        OperationLockPollInterval > TimeSpan.Zero && OperationLockPollInterval <= OperationLockTimeout &&
        HeartbeatInterval > TimeSpan.Zero && HeartbeatInterval <= TimeSpan.FromSeconds(10) &&
        Sync?.IsValid(TimeSpan.FromMinutes(15), CleanupTimeout) == true && Verify?.IsValid(TimeSpan.FromMinutes(15), CleanupTimeout) == true &&
        Repair?.IsValid(TimeSpan.FromMinutes(30), CleanupTimeout) == true && Status?.IsValid(TimeSpan.FromMinutes(60), CleanupTimeout) == true;
}
