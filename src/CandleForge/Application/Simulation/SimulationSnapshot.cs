using CandleForge.Domain;

namespace CandleForge.Application;

public sealed record SimulationSnapshot(Guid RunId, IReadOnlyList<Candle> Candles);
