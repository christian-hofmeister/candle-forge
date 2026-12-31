namespace CandleForge.Application.Configuration;

public sealed class ThrottlePolicy
{
    public string Provider { get; set; } = "";
    public string Service { get; set; } = "";
    public string Scope { get; set; } = "shared-egress";
    public int RequestCost { get; set; } = 1;
    public int MaxConcurrency { get; set; } = 1;
    public TimeSpan MinimumInterval { get; set; } = TimeSpan.FromMilliseconds(250);
    public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan FailureCooldown { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan MissingRetryAfterCooldown { get; set; } = TimeSpan.FromMinutes(5);
    // Indexed settings bind in place. A List would append configured entries to
    // default budgets and could silently retain a second, unintended window.
    public Dictionary<int, ThrottleWindow> Windows { get; set; } = new();

    public bool IsValid() => 
        !string.IsNullOrWhiteSpace(Provider) && 
        !string.IsNullOrWhiteSpace(Service) &&
        !string.IsNullOrWhiteSpace(Scope) && 
        Scope.Length <= 256 && 
        RequestCost is >= 1 and <= 1000000 &&
        MaxConcurrency is >= 1 and <= 64 && 
        MinimumInterval >= TimeSpan.Zero && 
        MinimumInterval <= TimeSpan.FromMinutes(1) &&
        MaxWait > TimeSpan.Zero && 
        MaxWait <= TimeSpan.FromMinutes(5) && 
        FailureCooldown > TimeSpan.Zero &&
        FailureCooldown <= TimeSpan.FromMinutes(5) && 
        MissingRetryAfterCooldown >= TimeSpan.FromMinutes(1) &&
        MissingRetryAfterCooldown <= TimeSpan.FromDays(7) && 
        Windows.Count <= 8 &&
        Windows.Values.All(w => w.Seconds is >= 1 and <= 86400 && 
        w.Capacity >= RequestCost && 
        w.Capacity <= 1000000000) &&
        Windows.Values.Select(w => w.Seconds).Distinct().Count() == Windows.Count;
}
