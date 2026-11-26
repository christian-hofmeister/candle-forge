namespace CandleForge.Domain;

public interface IStrategyParameters
{
    int LookbackBars { get; }
    void Validate();
}
