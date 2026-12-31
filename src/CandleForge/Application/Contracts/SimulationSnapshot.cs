using CandleForge.Domain;

namespace CandleForge.Application.Contracts;

public sealed record SimulationSnapshot(Guid RunId, IReadOnlyList<Candle> Candles);
