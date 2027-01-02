using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.UseCases;

namespace CandleForge;

/// <summary>
/// Command-line interface for managing market data series.
/// </summary>
internal sealed class SeriesCli(ManageMarketSeries management, OnboardMarketSeries onboarding)
{

    /// <summary>
    /// Executes the specified series command.
    /// </summary>
    /// <param name="command">The series command to execute.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The exit code of the command execution.</returns>
    public async Task<int> ExecuteAsync(SeriesCommand command, CancellationToken cancellationToken)
    {
        if (command.Action == "list")
        {
            var series = await management.ListAsync(cancellationToken);
            if (command.Json) WriteJson(series);
            else if (series.Count == 0) Console.WriteLine("No registered market data series.");
            else foreach (var item in series) WriteListItem(item);
            return 0;
        }
        var identity = command.Identity!;
        switch (command.Action)
        {
            case "add":
                WriteJson(await management.RegisterAsync(identity, command.Start, command.Evidence, cancellationToken));
                return 0;
            case "show":
                WriteJson(await management.ShowAsync(identity, cancellationToken));
                return 0;
            case "configure":
                if (command.Sync is null && command.Verify is null && command.Repair is null && command.Status is null)
                    throw new MarketSeriesOperationException("Specify at least one operation setting.");
                WriteJson(await management.ConfigureAsync(identity, command.Sync, command.Verify, command.Repair, command.Status, cancellationToken));
                return 0;
            case "disable":
                WriteJson(await management.DisableAsync(identity, cancellationToken));
                return 0;
            case "onboard":
                var result = await onboarding.ExecuteAsync(identity, command.ArchiveUntil, command.SyncStart, cancellationToken);
                WriteJson(result);
                return result.ExitCode;
            case "enable":
                var assessment = await onboarding.EnableAsync(identity, command.AcceptUnresolved, command.Note, cancellationToken);
                WriteJson(assessment);
                return assessment.ExitCode;
            default:
                throw new MarketSeriesOperationException("Unsupported series action.");
        }
    }

    private static void WriteListItem(MarketDataSeries series) => Console.WriteLine(
        $"{series.Identity.Provider} {series.Identity.Instrument} {series.Identity.IntervalSeconds}s " +
        $"start={series.RequestedStart:O} state={(series.IsReady ? "Ready" : "Pending")} enabled={series.Enabled} " +
        $"sync={series.Operations.Sync} verify={series.Operations.Verify} repair={series.Operations.Repair} status={series.Operations.Status}");

    private static void WriteJson<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value,
        new JsonSerializerOptions { WriteIndented = true }));
}
