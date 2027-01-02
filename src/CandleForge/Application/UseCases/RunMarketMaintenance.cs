using CandleForge.Application.Configuration;
using CandleForge.Application.Contracts;
using CandleForge.Application.Exceptions;
using CandleForge.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CandleForge.Application.UseCases;

/// <summary>Runs a fair, bounded, sequential batch for one maintenance operation.</summary>
public sealed class RunMarketMaintenance(
    IMarketMaintenanceOperationLock operationLock,
    IOptions<MarketMaintenanceOptions> configuration, 
    TimeProvider clock, 
    ILogger<RunMarketMaintenance> logger)
{
    /// <summary>
    /// Executes the specified maintenance operation using the provided executor.
    /// </summary>
    /// <param name="operation">The maintenance operation to execute.</param>
    /// <param name="executor">The executor responsible for performing the maintenance work.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation, containing the result of the maintenance batch execution.</returns>
    /// <exception cref="ArgumentException"></exception>
    public async Task<MaintenanceBatchResult> ExecuteAsync(MaintenanceOperation operation, IMarketMaintenanceExecutor executor,
        CancellationToken cancellationToken)
    {
        var options = configuration.Value;
        if (!options.IsValid()) throw new ArgumentException("Invalid market maintenance settings.");
        var budget = options.BudgetFor(operation);
        var invocationId = Guid.NewGuid();
        var started = clock.GetUtcNow();
        var window = MaintenanceRunWindow.Capture(started, options.VerifyMinutes);
        using var jobBudget = new CancellationTokenSource(budget.Job, clock);
        using var dispatch = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, jobBudget.Token);
        var attempts = new List<MaintenanceAttemptResult>();
        int selected = 0, attempted = 0, skipped = 0, recovered = 0;
        bool busy = false, budgetExpired = false;
        string? globalError = null;

        try
        {
            await using var lease = await operationLock.TryAcquireAsync(operation, dispatch.Token);
            if (lease is null) busy = true;
            else
            {
                using var run = CancellationTokenSource.CreateLinkedTokenSource(dispatch.Token, lease.OwnershipLost);
                try
                {
                    recovered = await lease.Store.RecoverInterruptedAsync(clock.GetUtcNow(), run.Token);
                    var candidates = await lease.Store.SelectEligibleAsync(run.Token);
                    selected = candidates.Count;
                    foreach (var identity in candidates)
                    {
                        run.Token.ThrowIfCancellationRequested();
                        var claim = await lease.Store.TryClaimAsync(identity, Guid.NewGuid(), clock.GetUtcNow(), run.Token);
                        if (claim is null)
                        {
                            skipped++;
                            logger.LogInformation("Maintenance {InvocationId} {Operation} skipped {Provider} {Instrument} {IntervalSeconds}: no longer eligible",
                                invocationId, operation, identity.Provider, identity.Instrument, identity.IntervalSeconds);
                            continue;
                        }

                        attempted++;
                        var item = await ExecuteClaimAsync(invocationId, operation, window, claim, executor, lease,
                            budget.PerSeries, options.CleanupTimeout, run.Token, jobBudget.Token, cancellationToken);
                        attempts.Add(item);
                    }
                }
                catch (Exception) when (lease.OwnershipLost.IsCancellationRequested)
                {
                    // A successor holding the operation lease alone can recover an abandoned Running attempt.
                    globalError = "MaintenanceLeaseLost";
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (OperationCanceledException) when (jobBudget.IsCancellationRequested) { budgetExpired = true; }
        catch (Exception exception)
        {
            // Registry-wide failures abort dispatch, rather than performing work without durable tracking.
            globalError = ErrorType(exception);
        }

        budgetExpired |= attempts.Any(item => item.Execution.ErrorCode == "JobBudgetExpired");
        var result = new MaintenanceBatchResult(invocationId, operation, started, AtLeast(started, clock.GetUtcNow()), window,
            selected, attempted, skipped, recovered, attempts.AsReadOnly(), busy, budgetExpired, cancellationToken.IsCancellationRequested, globalError);
        logger.LogInformation("Maintenance {InvocationId} {Operation} selected {Selected}, attempted {Attempted}, succeeded {Succeeded}, no work {NoWork}, skipped {Skipped}, failed {Failed}, unresolved {Unresolved}, deferred {Deferred}, incomplete {Incomplete}, busy series {Busy}, operation busy {OperationBusy}, budget expired {BudgetExpired}, cancelled attempts {CancelledAttempts}, cancelled {Cancelled}, recovered {RecoveredInterrupted}, error {GlobalError}, exit {ExitCode}",
            invocationId, operation, result.Selected, result.Attempted, result.Succeeded, result.NoWork, result.Skipped,
            result.Failed, result.Unresolved, result.Deferred, result.IncompleteAttempts, result.Busy, result.OperationBusy,
            result.BudgetExpired, result.CancelledAttempts, result.Cancelled, result.RecoveredInterrupted, globalError, result.ExitCode);
        return result;
    }

    /// <summary>
    /// Executes a single maintenance claim for the specified market series.
    /// </summary>
    /// <param name="invocationId">The unique identifier for the maintenance invocation.</param>
    /// <param name="operation">The maintenance operation to execute.</param>
    /// <param name="window">The maintenance run window.</param>
    /// <param name="claim">The maintenance claim to execute.</param>
    /// <param name="executor">The executor responsible for performing the maintenance work.</param>
    /// <param name="lease">The lease associated with the maintenance operation.</param>
    /// <param name="perSeriesBudget">The time budget allocated for the series.</param>
    /// <param name="cleanupTimeout">The timeout for cleanup operations.</param>
    /// <param name="runToken">A token to monitor for cancellation of the overall run.</param>
    /// <param name="jobBudget">A token to monitor for cancellation due to job budget expiration.</param>
    /// <param name="callerToken">A token to monitor for cancellation by the caller.</param>
    /// <returns>A task representing the asynchronous operation, containing the result of the maintenance attempt.</returns>
    private async Task<MaintenanceAttemptResult> ExecuteClaimAsync(
        Guid invocationId, 
        MaintenanceOperation operation,
        MaintenanceRunWindow window, 
        MaintenanceClaim claim, 
        IMarketMaintenanceExecutor executor, 
        IMarketMaintenanceLease lease,
        TimeSpan perSeriesBudget, 
        TimeSpan cleanupTimeout, 
        CancellationToken runToken, 
        CancellationToken jobBudget,
        CancellationToken callerToken)
    {
        var identity = claim.Series.Identity;
        var scope = window.ScopeFor(operation, claim.Series.RequestedStart);
        using var seriesBudget = new CancellationTokenSource(perSeriesBudget, clock);
        using var executionToken = CancellationTokenSource.CreateLinkedTokenSource(runToken, seriesBudget.Token);
        MaintenanceExecutionResult execution;
        try
        {
            executionToken.Token.ThrowIfCancellationRequested();
            if (claim.SyncProgress is not { } sync || sync.Cursor <= sync.Start || sync.Cursor <= claim.Series.RequestedStart)
                execution = new(MaintenanceOutcome.Failed, ErrorCode: "MissingSyncProgress");
            else if (operation != MaintenanceOperation.Sync && scope is null)
                execution = new(MaintenanceOutcome.NoWork);
            else
            {
                execution = await executor.ExecuteAsync(new(invocationId, operation, claim, window, scope), executionToken.Token);
                executionToken.Token.ThrowIfCancellationRequested();
                ValidateExecution(execution);
            }
        }
        catch (Exception) when (lease.OwnershipLost.IsCancellationRequested) { throw new MaintenanceLeaseLostException(); }
        catch (Exception) when (callerToken.IsCancellationRequested)
        { execution = new(MaintenanceOutcome.Cancelled, ErrorCode: "CallerCancelled"); }
        catch (Exception) when (jobBudget.IsCancellationRequested || seriesBudget.IsCancellationRequested)
        { execution = new(MaintenanceOutcome.Deferred, ErrorCode: jobBudget.IsCancellationRequested ? "JobBudgetExpired" : "SeriesBudgetExpired"); }
        catch (WriterLockTimeoutException)
        { execution = new(MaintenanceOutcome.Deferred, 4, ErrorCode: "WriterLockTimeout"); }
        catch (Exception exception)
        { execution = new(MaintenanceOutcome.Failed, ErrorCode: ErrorType(exception)); }

        // The metadata completion must not inherit a cancelled child or dispatch budget. If the operation
        // session was lost, leave Running for recovery under the next lease instead of writing stale state.
        lease.OwnershipLost.ThrowIfCancellationRequested();
        execution = execution with { Scope = execution.Scope ?? scope };
        var finished = AtLeast(claim.StartedAt, clock.GetUtcNow());
        using var cleanup = new CancellationTokenSource(cleanupTimeout, clock);
        using var completion = CancellationTokenSource.CreateLinkedTokenSource(cleanup.Token, lease.OwnershipLost);
        try
        {
            await lease.Store.CompleteAsync(claim, execution, finished, completion.Token);
        }
        catch (OperationCanceledException exception) when (cleanup.IsCancellationRequested && !lease.OwnershipLost.IsCancellationRequested)
        {
            throw new MaintenanceAttemptPersistenceException(exception);
        }
        logger.LogInformation("Maintenance {InvocationId} {AttemptId} {Operation} {Provider} {Instrument} {IntervalSeconds} [{ScopeStart}, {ScopeEnd}) {Duration} {Outcome}, child exit {ChildExitCode}, actual {Actual}, missing {Missing}, error {ErrorCode}",
            invocationId, claim.AttemptId, operation, identity.Provider, identity.Instrument, identity.IntervalSeconds,
            execution.Scope?.Start, execution.Scope?.End, finished - claim.StartedAt, execution.Outcome,
            execution.ChildExitCode, execution.Summary?.Actual, execution.Summary?.Missing, execution.ErrorCode);
        return new(identity, claim.AttemptId, claim.StartedAt, finished, execution);
    }

    /// <summary>
    /// Validates the given maintenance execution result.
    /// </summary>
    /// <param name="result">The maintenance execution result to validate.</param>
    /// <exception cref="InvalidDataException">Thrown if the execution result is invalid.</exception>
    private static void ValidateExecution(MaintenanceExecutionResult result)
    {
        if (result.Outcome is not (MaintenanceOutcome.Succeeded or MaintenanceOutcome.NoWork or MaintenanceOutcome.Unresolved or MaintenanceOutcome.Failed or MaintenanceOutcome.Deferred) ||
            result.ChildExitCode < 0 || result.ErrorCode is { } code && (code.Length is < 1 or > 128 ||
                code.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-' or '.'))))
            throw new InvalidDataException("Invalid maintenance execution outcome.");
    }

    private static string ErrorType(Exception exception) => exception.GetType().Name;
    private static DateTimeOffset AtLeast(DateTimeOffset minimum, DateTimeOffset value) => value < minimum ? minimum : value;
}
