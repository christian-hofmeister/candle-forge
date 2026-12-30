namespace CandleForge.Application.Configuration;

public sealed class ThrottleWindow
{
    public int Seconds { get; set; }
    public int Capacity { get; set; }
}
