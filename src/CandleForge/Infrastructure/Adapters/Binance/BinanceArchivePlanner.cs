using System.Globalization;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;

namespace CandleForge.Infrastructure.Adapters.Binance;

public sealed class BinanceArchivePlanner(TimeProvider timeProvider) : IArchivePlanner
{
    public IEnumerable<ArchiveDownloadRequest> Plan(ImportRequest request)
        => Plan(request, timeProvider.GetUtcNow());

    public IEnumerable<ArchiveDownloadRequest> Plan(ImportRequest request, DateTimeOffset asOf)
    {
        if (request.Provider != MarketProviders.BinanceSpot || request.IntervalSeconds != 60)
            throw new ArgumentException("Archive planning supports Binance Spot one-minute requests only.", nameof(request));
        return Enumerate(request, asOf);
    }

    private static IEnumerable<ArchiveDownloadRequest> Enumerate(ImportRequest request, DateTimeOffset now)
    {
        var cursor = request.Start;
        while (cursor < request.End)
        {
            var month = new DateTimeOffset(cursor.Year, cursor.Month, 1, 0, 0, 0, TimeSpan.Zero);
            var monthly = PublicationWindowEnd(month, true) <= now;
            var start = monthly ? month : new DateTimeOffset(cursor.Date, TimeSpan.Zero);
            var end = monthly ? start.AddMonths(1) : start.AddDays(1);
            var selectedEnd = end < request.End ? end : request.End;
            var market = new ImportRequest(request.Instrument, 60, cursor, selectedEnd, request.Provider);
            yield return CreateRequest(market, start, monthly);
            cursor = selectedEnd;
        }
    }

    internal static ArchiveDownloadRequest CreateRequest(ImportRequest market, DateTimeOffset start, bool monthly)
    {
        var period = monthly ? "monthly" : "daily";
        var date = start.ToString(monthly ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var name = $"{market.Instrument}-1m-{date}.zip";
        var origin = new Uri($"https://data.binance.vision/data/spot/{period}/klines/{market.Instrument}/1m/{name}");
        return new(market, origin, start, monthly ? start.AddMonths(1) : start.AddDays(1), PublicationWindowEnd(start, monthly));
    }

    private static DateTimeOffset PublicationWindowEnd(DateTimeOffset start, bool monthly)
    {
        if (!monthly) return start.AddDays(2);
        var next = start.AddMonths(1);
        var daysToMonday = ((int)DayOfWeek.Monday - (int)next.DayOfWeek + 7) % 7;
        // The specification gives a publication day, not a guaranteed publication instant.
        return next.AddDays(daysToMonday + 1);
    }
}
