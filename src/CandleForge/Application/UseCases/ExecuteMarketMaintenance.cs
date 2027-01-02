using System.Text.Json;
using CandleForge.Application.Contracts;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;

namespace CandleForge.Application.UseCases;

/// <summary>Executes existing market operations within the scheduler's captured window.</summary>
public sealed class ExecuteMarketMaintenance(
    TrackRestSynchronization sync, 
    VerifyHistoricalData verify,
    RepairHistoricalData repair, 
    BuildMarketStatus status, 
    ILogger<ExecuteMarketMaintenance> logger) 
        : IMarketMaintenanceExecutor
{
    public async Task<MaintenanceExecutionResult> ExecuteAsync(MaintenanceWork work, CancellationToken cancellationToken)
    {
        var identity = work.Claim.Series.Identity;
        if (work.Operation == MaintenanceOperation.Sync)
        {
            var result = await sync.ExecuteScheduledAsync(identity.Instrument, work.Window.CompletedCutoff, cancellationToken);
            var outcome = result.ExitCode switch
            {
                0 => MaintenanceOutcome.Succeeded,
                2 => MaintenanceOutcome.NoWork,
                3 => MaintenanceOutcome.Unresolved,
                _ => MaintenanceOutcome.Failed
            };
            return new(outcome, result.ExitCode, result.EvaluatedScope,
                new() { Pages = result.Pages, Actual = result.Candles, Missing = result.MissingIntervals });
        }

        if (work.Scope is not { } scope) return new(MaintenanceOutcome.NoWork);
        var market = new ImportRequest(identity.Instrument, identity.IntervalSeconds, scope.Start, scope.End, identity.Provider);
        switch (work.Operation)
        {
            case MaintenanceOperation.Verify:
                var verification = await verify.ExecuteAsync(market, cancellationToken);
                Report(work, "Verification", verification);
                return QualityResult(verification, verification.ExitCode, scope);
            case MaintenanceOperation.Status:
                var report = await status.ExecuteAsync(identity.Provider, identity.Instrument, identity.IntervalSeconds,
                    scope.Start, scope.End, cancellationToken);
                Report(work, "Status", report);
                return QualityResult(report.Verification, report.ExitCode, scope);
            case MaintenanceOperation.Repair:
                return await RepairWindowAsync(work, market, scope, cancellationToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(work));
        }
    }

    private async Task<MaintenanceExecutionResult> RepairWindowAsync(MaintenanceWork work, ImportRequest market,
        MaintenanceScope scope, CancellationToken token)
    {
        var before = await verify.ExecuteAsync(market, token);
        Report(work, "BeforeRepair", before);
        long inserted = 0, replaced = 0, conflicts = 0, unavailable = 0;
        // A truncated finding list cannot establish the complete repair plan.
        if (before.OmittedFindings == 0)
        {
            foreach (var finding in before.Findings.Where(finding => finding.Kind == "Missing"))
            {
                for (var start = finding.Start; start < finding.End;)
                {
                    token.ThrowIfCancellationRequested();
                    var end = start.AddMinutes(Math.Min(1000, (finding.End - start).TotalMinutes));
                    var batch = new ImportRequest(market.Instrument, market.IntervalSeconds, start, end, market.Provider);
                    var result = await repair.ExecuteAsync(batch, false, token);
                    Report(work, "RepairBatch", result);
                    inserted += result.Counts.Inserted;
                    replaced += result.Counts.Replaced;
                    conflicts += result.Counts.Conflicts;
                    unavailable += result.Counts.Unavailable;
                    start = end;
                }
            }
        }
        var after = await verify.ExecuteAsync(market, token);
        Report(work, "AfterRepair", after);
        var exitCode = after.ExitCode != 0 || before.OmittedFindings > 0 || conflicts > 0 || unavailable > 0 ? 2 : 0;
        var execution = QualityResult(after, exitCode, scope);
        return execution with
        {
            Summary = execution.Summary! with
            {
                Inserted = inserted, Replaced = replaced, Conflicts = conflicts, Unavailable = unavailable
            }
        };
    }

    private static MaintenanceExecutionResult QualityResult(VerificationReport report, int exitCode, MaintenanceScope scope) =>
        new(exitCode == 0 ? MaintenanceOutcome.Succeeded : MaintenanceOutcome.Unresolved, exitCode, scope,
            new()
            {
                Actual = report.Actual, Expected = report.Expected, Missing = report.Missing, Invalid = report.Invalid,
                UnknownIntervals = report.UnknownIntervals, ExcludedIntervals = report.ExcludedIntervals,
                Unexpected = report.Unexpected, ProvenanceConflicts = report.ProvenanceConflicts,
                UnresolvedArchiveIntervals = report.ArchiveAnomalies.UnresolvedIntervals,
                ScannedMonths = report.Execution?.ScannedMonths, ReusedMonths = report.Execution?.ReusedMonths,
                InvalidatedMonths = report.Execution?.InvalidatedMonths
            });

    private void Report<T>(MaintenanceWork work, string kind, T report) =>
        logger.LogInformation("Maintenance {InvocationId} {AttemptId} {Operation} {Instrument} {ReportKind}: {ReportJson}",
            work.InvocationId, work.Claim.AttemptId, work.Operation, work.Claim.Series.Identity.Instrument,
            kind, JsonSerializer.Serialize(report));
}
