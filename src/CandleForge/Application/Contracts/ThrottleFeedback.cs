namespace CandleForge.Application.Contracts;

public sealed record ThrottleFeedback(TimeSpan? Cooldown, IReadOnlyDictionary<int, long> UsedWeights);
