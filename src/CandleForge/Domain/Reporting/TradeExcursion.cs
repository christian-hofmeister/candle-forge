namespace CandleForge.Domain;

public sealed record TradeExcursion(decimal FavorableAmount, decimal FavorablePercent,
    decimal AdverseAmount, decimal AdversePercent);
