using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Jobs;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>A failed scan deletes nothing, and the other resource groups still run.</summary>
public sealed partial class InventorySyncCoordinator(IBackgroundOperationRunner runner, TimeProvider time, ILogger<InventorySyncCoordinator> logger)
{
    public const int BatchSize = 500;

    public const string LeaseName = "inventory-sync";

    // Long enough for one UPDATE, short enough not to hold a host's shutdown.
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Scans what <see cref="InventoryGroups"/> lists when the run starts. With nothing listed it takes no lease and records
    /// nothing, so no removal can follow from an empty list. The list is read again before the removal step.
    /// </summary>
    public async Task<InventoryRunResult> RunAsync(TimeSpan scanRetention, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scanRetention, InventoryRetention.MinimumKeep);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scanRetention, InventoryRetention.MaximumKeep);
        ArgumentNullException.ThrowIfNull(leaseTiming);

        var inventoried = await runner.RunAsync<InventoryGroups, InventoryGroupList>((groups, ct) => groups.ListAsync(ct), cancellationToken).ConfigureAwait(false);
        if (inventoried.Groups.Count == 0)
        {
            return new InventoryRunResult(InventoryRunEnd.NothingToScan, [], RetryAtUtc: null, inventoried.NotGroupNames);
        }

        foreach (var name in inventoried.NotGroupNames)
        {
            LogNotAGroupName(logger, name);
        }

        return await RunCoreAsync(
            inventoried.Groups, removeOthers: !inventoried.MoreThanListed, readAgainBeforeRemoval: true, scanRetention, leaseTiming, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A run over <paramref name="scopes"/> instead of what <see cref="InventoryGroups"/> lists: a test seam, never called by the job.</summary>
    internal Task<InventoryRunResult> RunAsync(IReadOnlyList<ResourceGroupScope> scopes, TimeSpan scanRetention, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentOutOfRangeException.ThrowIfLessThan(scanRetention, InventoryRetention.MinimumKeep);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scanRetention, InventoryRetention.MaximumKeep);
        ArgumentNullException.ThrowIfNull(leaseTiming);
        return RunCoreAsync(scopes, removeOthers: true, readAgainBeforeRemoval: false, scanRetention, leaseTiming, cancellationToken);
    }

    /// <summary>
    /// Writes only while holding the job lease (docs/17 "Job lease"). Removal follows the scans so the guard counts a
    /// replacing group's rows; retention runs last and keeps every record of runs after the latest finished.
    /// </summary>
    private async Task<InventoryRunResult> RunCoreAsync(
        IReadOnlyList<ResourceGroupScope> scopes, bool removeOthers, bool readAgainBeforeRemoval, TimeSpan scanRetention, JobLeaseTiming leaseTiming, CancellationToken cancellationToken)
    {
        var lease = new RunLease(runner, time, leaseTiming);
        var attempt = await lease.TryAcquireAsync(cancellationToken).ConfigureAwait(false);
        if (!attempt.Acquired)
        {
            LogLeaseHeldElsewhere(logger, attempt.HeldUntilUtc);
            return new InventoryRunResult(InventoryRunEnd.LeaseHeldElsewhere, [], attempt.HeldUntilUtc);
        }

        try
        {
            var creationKey = Guid.NewGuid();
            var run = await runner.RunAsync<InventoryRuns, InventoryRunStarted>((runs, ct) => runs.StartAsync(creationKey, ct), cancellationToken).ConfigureAwait(false);
            var outcomes = await SyncAsync(scopes, run.InventoryRunId, lease, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            if (removeOthers)
            {
                await RemoveGroupsNoLongerInventoriedAsync(scopes, readAgainBeforeRemoval, run.InventoryRunId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // The list was cut: a group past the cut is still mapped, and removing it would delete live rows.
                LogRemovalSkippedListCut(logger, scopes.Count);
            }

            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            await FinishRunAsync(run, cancellationToken).ConfigureAwait(false);
            await lease.EnsureHeldAsync(cancellationToken).ConfigureAwait(false);
            await DeleteExpiredAsync(scanRetention, cancellationToken).ConfigureAwait(false);
            return new InventoryRunResult(InventoryRunEnd.Ran, outcomes, RetryAtUtc: null);
        }
        catch (DomainException error) when (error.Code == JobLease.LostCode)
        {
            var cause = lease.LostCause ?? error.Code;
            LogLeaseLost(logger, cause);
            // Taken over: the new holder is running. Unconfirmed: if the release below fails too, the lease is free once it expires.
            var retryAt = cause == RunLease.TakenOver ? (DateTimeOffset?)null : time.GetUtcNow() + leaseTiming.Duration;
            return new InventoryRunResult(InventoryRunEnd.LeaseLost, [], retryAt);
        }
        finally
        {
            // Not the run's token: a stopping host still releases, so the next process needn't wait for the lease to expire.
            using var releaseTimeout = new CancellationTokenSource(ReleaseTimeout, time);
            await ReleaseAsync(lease, releaseTimeout.Token).ConfigureAwait(false);
        }
    }

    private async Task ReleaseAsync(RunLease lease, CancellationToken releaseToken)
    {
        try
        {
            await lease.ReleaseAsync(releaseToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || releaseToken.IsCancellationRequested)
        {
            LogLeaseNotReleased(logger, error.GetType().Name);
        }
    }

    /// <summary>Throws only when the host stops: a failed pass is logged, and what it didn't delete waits for the next run.</summary>
    internal async Task DeleteExpiredAsync(TimeSpan keep, CancellationToken cancellationToken)
    {
        try
        {
            var result = await runner.RunAsync<InventoryRetention, InventoryRetentionResult>(
                (retention, ct) => retention.DeleteExpiredAsync(keep, ct), cancellationToken).ConfigureAwait(false);
            if (result.ScansDeleted > 0 || result.RunsDeleted > 0)
            {
                LogExpiredDeleted(logger, result.ScansDeleted, result.RunsDeleted, keep.TotalDays);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogExpiredNotDeleted(logger, error.GetType().Name);
        }
    }

    /// <summary>Scans without the job lease, a run record or the removal step: a test seam, never called by the job.</summary>
    internal Task<IReadOnlyList<InventoryScanOutcome>> SyncAsync(IReadOnlyList<ResourceGroupScope> scopes, CancellationToken cancellationToken) =>
        SyncAsync(scopes, inventoryRunId: null, lease: null, cancellationToken);

    private async Task<IReadOnlyList<InventoryScanOutcome>> SyncAsync(IReadOnlyList<ResourceGroupScope> scopes, int? inventoryRunId, RunLease? lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var outcomes = new List<InventoryScanOutcome>(scopes.Count);
        foreach (var scope in scopes)
        {
            // The host is stopping: don't start another group. A scan cut off midway stays Running and deletes nothing.
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await SyncOneAsync(scope, inventoryRunId, lease, cancellationToken).ConfigureAwait(false));
        }

        return outcomes;
    }

    private async Task FinishRunAsync(InventoryRunStarted run, CancellationToken cancellationToken)
    {
        try
        {
            await runner.RunAsync<InventoryRuns>((runs, ct) => runs.FinishAsync(run.InventoryRunId, run.Version, ct), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogRunNotFinished(logger, run.InventoryRunId, error.GetType().Name);
        }
    }

    private async Task<InventoryScanOutcome> SyncOneAsync(ResourceGroupScope scope, int? inventoryRunId, RunLease? lease, CancellationToken cancellationToken)
    {
        await EnsureHeldAsync(lease, cancellationToken).ConfigureAwait(false);
        int scanId;
        try
        {
            scanId = await runner.RunAsync<InventorySync, int>(
                (sync, ct) => inventoryRunId is { } runId ? sync.StartAsync(scope, runId, ct) : sync.StartAsync(scope, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            if (error is DomainException domainError)
            {
                LogScanNotStartedWithCode(logger, scope.ResourceGroupName, domainError.Code);
            }
            else
            {
                LogScanNotStarted(logger, scope.ResourceGroupName, error.GetType().Name);
            }

            return new InventoryScanOutcome(scope, ScanId: null, Succeeded: false, 0, 0);
        }

        var seen = 0;
        try
        {
            await runner.RunAsync<InventorySync>((sync, ct) => sync.EnsureNewestAsync(scanId, scope, ct), cancellationToken).ConfigureAwait(false);
            seen = await runner.RunAsync<InventoryScanner, int>((scanner, ct) => WriteBatchesAsync(scanner, scanId, scope, lease, ct), cancellationToken).ConfigureAwait(false);
            await EnsureHeldAsync(lease, cancellationToken).ConfigureAwait(false);
            var removed = await runner.RunAsync<InventorySync, int>((sync, ct) => sync.CompleteAsync(scanId, scope, seen, ct), cancellationToken).ConfigureAwait(false);
            return new InventoryScanOutcome(scope, scanId, Succeeded: true, seen, removed);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && !IsLeaseLost(error))
        {
            // Includes TaskCanceledException from an HTTP timeout: only the host stopping skips this branch.
            string failureCode;
            if (error is DomainException { Code.Length: <= InventoryScan.FailureCodeMaxLength } domainError)
            {
                failureCode = domainError.Code;
                if (failureCode == InventoryScan.ScanIdNotNewerCode)
                {
                    LogScanRefusedNeedsAdministrator(logger, scope.ResourceGroupName, scanId, failureCode);
                }
                else if (domainError.Kind == DomainErrorKind.Rule)
                {
                    LogScanRefused(logger, scope.ResourceGroupName, scanId, failureCode);
                }
                else
                {
                    LogScanFailedWithCode(logger, scope.ResourceGroupName, scanId, failureCode);
                }
            }
            else
            {
                failureCode = InventoryScan.ScanErrorCode;
                LogScanFailed(logger, scope.ResourceGroupName, scanId, error.GetType().Name);
            }

            await EnsureHeldAsync(lease, cancellationToken).ConfigureAwait(false);
            await MarkFailedAsync(scope, scanId, seen, failureCode, cancellationToken).ConfigureAwait(false);
            return new InventoryScanOutcome(scope, scanId, Succeeded: false, seen, 0);
        }
    }

    private async Task MarkFailedAsync(ResourceGroupScope scope, int scanId, int seen, string failureCode, CancellationToken cancellationToken)
    {
        try
        {
            await runner.RunAsync<InventorySync>((sync, ct) => sync.FailAsync(scanId, seen, failureCode, ct), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogScanNotMarkedFailed(logger, scope.ResourceGroupName, scanId, error.GetType().Name);
        }
    }

    // An environment removed before the run and mapped again while it scanned is in the fresh list only; one removed
    // meanwhile is in the scanned list only. Keeping both deletes neither; the next run removes what is really gone.
    private async Task RemoveGroupsNoLongerInventoriedAsync(IReadOnlyList<ResourceGroupScope> scanned, bool readAgain, int inventoryRunId, CancellationToken cancellationToken)
    {
        var keep = scanned;
        if (readAgain)
        {
            InventoryGroupList fresh;
            try
            {
                fresh = await runner.RunAsync<InventoryGroups, InventoryGroupList>((groups, ct) => groups.ListAsync(ct), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                LogUnconfiguredRemovalFailed(logger, error.GetType().Name);
                return;
            }

            if (fresh.MoreThanListed)
            {
                LogRemovalSkippedListCut(logger, fresh.Groups.Count);
                return;
            }

            if (fresh.Groups.Count == 0)
            {
                LogRemovalSkippedNothingInventoried(logger);
                return;
            }

            keep = [.. scanned.Concat(fresh.Groups).DistinctBy(g => (g.SubscriptionId, ResourceGroupNames.KeyOf(g.ResourceGroupName)))];
        }

        await RemoveUnconfiguredGroupsAsync(keep, inventoryRunId, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveUnconfiguredGroupsAsync(IReadOnlyList<ResourceGroupScope> scopes, int inventoryRunId, CancellationToken cancellationToken)
    {
        try
        {
            var removals = await runner.RunAsync<InventorySync, IReadOnlyList<UnconfiguredGroupRemoval>>(
                (sync, ct) => sync.RemoveUnconfiguredGroupsAsync(scopes, inventoryRunId, ct), cancellationToken).ConfigureAwait(false);
            foreach (var removal in removals)
            {
                LogUnconfiguredGroupRemoved(logger, removal.ResourceGroup, removal.ItemsRemoved);
            }
        }
        catch (DomainException error) when (error.Kind == DomainErrorKind.Rule && !cancellationToken.IsCancellationRequested)
        {
            LogUnconfiguredRemovalRefused(logger, error.Code);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            LogUnconfiguredRemovalFailed(logger, error.GetType().Name);
        }
    }

    private async Task<int> WriteBatchesAsync(InventoryScanner scanner, int scanId, ResourceGroupScope scope, RunLease? lease, CancellationToken cancellationToken)
    {
        var seen = 0;
        var batch = new List<InventoryResource>(BatchSize);
        await foreach (var resource in scanner.ScanAsync(scope, cancellationToken).ConfigureAwait(false))
        {
            batch.Add(resource);
            if (batch.Count == BatchSize)
            {
                seen += await FlushAsync(batch, scanId, scope, lease, cancellationToken).ConfigureAwait(false);
            }
        }

        seen += await FlushAsync(batch, scanId, scope, lease, cancellationToken).ConfigureAwait(false);
        return seen;
    }

    private async Task<int> FlushAsync(List<InventoryResource> batch, int scanId, ResourceGroupScope scope, RunLease? lease, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return 0;
        }

        var copy = batch.ToArray();
        batch.Clear();
        await EnsureHeldAsync(lease, cancellationToken).ConfigureAwait(false);
        var result = await runner.RunAsync<InventorySync, InventoryBatchResult>((sync, ct) => sync.ApplyBatchAsync(scanId, scope, copy, ct), cancellationToken).ConfigureAwait(false);
        if (result.Skipped > 0)
        {
            LogSkipped(logger, scope.ResourceGroupName, result.Skipped);
        }

        // Skipped resources exist in Azure too, so they count as seen.
        return result.Added + result.Updated + result.Skipped;
    }

    private static Task EnsureHeldAsync(RunLease? lease, CancellationToken cancellationToken) =>
        lease?.EnsureHeldAsync(cancellationToken) ?? Task.CompletedTask;

    private static bool IsLeaseLost(Exception error) => error is DomainException { Code: JobLease.LostCode };

    /// <summary>One run's hold on the job lease. Each run is a new owner, so a lease left by an earlier run is never mistaken for this one's.</summary>
    private sealed class RunLease(IBackgroundOperationRunner runner, TimeProvider time, JobLeaseTiming timing)
    {
        private readonly Guid _ownerId = Guid.NewGuid();
        private DateTimeOffset _confirmedAt;

        public const string TakenOver = "TakenOver";

        public async Task<JobLeaseAttempt> TryAcquireAsync(CancellationToken cancellationToken)
        {
            var askedAt = time.GetUtcNow();
            var attempt = await runner.RunAsync<JobLeases, JobLeaseAttempt>(
                (leases, ct) => leases.TryAcquireAsync(LeaseName, _ownerId, timing.Duration, ct), cancellationToken).ConfigureAwait(false);
            _confirmedAt = askedAt;
            return attempt;
        }

        /// <summary>
        /// Throws <see cref="JobLease.LostCode"/> when the lease can't be confirmed. Until a renewal is due no database
        /// call is needed: the last confirmation still leaves more than half the lease.
        /// </summary>
        public async Task EnsureHeldAsync(CancellationToken cancellationToken)
        {
            var askedAt = time.GetUtcNow();
            if (askedAt - _confirmedAt < timing.RenewAfter)
            {
                return;
            }

            bool renewed;
            try
            {
                renewed = await runner.RunAsync<JobLeases, bool>(
                    (leases, ct) => leases.RenewAsync(LeaseName, _ownerId, timing.Duration, ct), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested)
            {
                // Unconfirmed counts as lost: the lease may expire and pass to another process during the next write.
                throw Lost(error.GetType().Name);
            }

            if (!renewed)
            {
                throw Lost(TakenOver);
            }

            _confirmedAt = askedAt;
        }

        /// <summary>Why the lease was lost: "TakenOver", or the type of the error that stopped the renewal.</summary>
        public string? LostCause { get; private set; }

        private DomainException Lost(string cause)
        {
            LostCause = cause;
            return new DomainException(JobLease.LostCode, DomainErrorKind.Conflict, "The job lease is no longer this run's, so the run stopped before its next write.");
        }

        public Task ReleaseAsync(CancellationToken cancellationToken) =>
            runner.RunAsync<JobLeases>((leases, ct) => leases.ReleaseAsync(LeaseName, _ownerId, ct), cancellationToken);
    }

    // Never the exception message: Azure error messages can carry resource names and request details.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} failed with {ErrorType}; nothing was deleted.")]
    private static partial void LogScanFailed(ILogger logger, string resourceGroup, int scanId, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} was refused with {ErrorCode}; nothing was deleted.")]
    private static partial void LogScanRefused(ILogger logger, string resourceGroup, int scanId, string errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} was refused with {ErrorCode}; nothing was deleted, and scans stay refused until an administrator fixes the scan id counter (docs/17, \"Database\").")]
    private static partial void LogScanRefusedNeedsAdministrator(ILogger logger, string resourceGroup, int scanId, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} failed with {ErrorCode}; nothing was deleted.")]
    private static partial void LogScanFailedWithCode(ILogger logger, string resourceGroup, int scanId, string errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory scan of resource group {ResourceGroup} could not be started: {ErrorType}; nothing was deleted.")]
    private static partial void LogScanNotStarted(ILogger logger, string resourceGroup, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory scan of resource group {ResourceGroup} could not be started: {ErrorCode}; nothing was deleted.")]
    private static partial void LogScanNotStartedWithCode(ILogger logger, string resourceGroup, string errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} failed and could not be marked Failed: {ErrorType}.")]
    private static partial void LogScanNotMarkedFailed(ILogger logger, string resourceGroup, int scanId, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory of resource group {ResourceGroup}: {Count} resources had values the table can't hold and were skipped.")]
    private static partial void LogSkipped(ILogger logger, string resourceGroup, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory of resource group {ResourceGroup} removed: no project environment maps it and it is not in Inventory:ResourceGroups; {Count} rows deleted.")]
    private static partial void LogUnconfiguredGroupRemoved(ILogger logger, string resourceGroup, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing resource groups that no project environment maps and Inventory:ResourceGroups doesn't list was refused with {ErrorCode}; nothing was deleted.")]
    private static partial void LogUnconfiguredRemovalRefused(ILogger logger, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing resource groups that no project environment maps and Inventory:ResourceGroups doesn't list failed with {ErrorType}; nothing was deleted.")]
    private static partial void LogUnconfiguredRemovalFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory sync removed no resource group: environments map more groups than the {Count} one run lists.")]
    private static partial void LogRemovalSkippedListCut(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory sync removed no resource group: nothing was inventoried any more when the removal step ran.")]
    private static partial void LogRemovalSkippedNothingInventoried(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An environment maps {ResourceGroup}, which isn't a valid Azure resource group name; the inventory doesn't scan it.")]
    private static partial void LogNotAGroupName(ILogger logger, string resourceGroup);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory run {RunId} could not be marked finished: {ErrorType}; the page keeps judging the previous finished run.")]
    private static partial void LogRunNotFinished(ILogger logger, int runId, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory retention deleted {ScansDeleted} scan records and {RunsDeleted} runs older than {RetentionDays} days.")]
    private static partial void LogExpiredDeleted(ILogger logger, int scansDeleted, int runsDeleted, double retentionDays);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory retention failed with {ErrorType}; what it didn't delete is deleted after the next run.")]
    private static partial void LogExpiredNotDeleted(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync skipped: another process holds the job lease until {HeldUntilUtc}.")]
    private static partial void LogLeaseHeldElsewhere(ILogger logger, DateTimeOffset? heldUntilUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory sync stopped before its next write: the job lease is no longer this run's ({Cause}); the run stays unfinished.")]
    private static partial void LogLeaseLost(ILogger logger, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory sync could not release the job lease: {ErrorType}; another process can run once it expires.")]
    private static partial void LogLeaseNotReleased(ILogger logger, string errorType);
}

public sealed record InventoryScanOutcome(ResourceGroupScope Scope, int? ScanId, bool Succeeded, int ItemsSeen, int ItemsRemoved);

public enum InventoryRunEnd
{
    Ran = 0,
    LeaseHeldElsewhere = 1,
    LeaseLost = 2,
    NothingToScan = 3,
}

/// <summary>
/// <see cref="Outcomes"/> is empty unless the run <see cref="InventoryRunEnd.Ran"/>. <see cref="RetryAtUtc"/>: for a run that
/// didn't run or stopped, when trying again can get the lease; null when it ran, or when a takeover means another run is under way.
/// </summary>
/// <param name="NotGroupNames">With <see cref="InventoryRunEnd.NothingToScan"/>: the environment rows left out because Azure never gives a group that name.</param>
public sealed record InventoryRunResult(
    InventoryRunEnd End, IReadOnlyList<InventoryScanOutcome> Outcomes, DateTimeOffset? RetryAtUtc, IReadOnlyList<string>? NotGroupNames = null);
