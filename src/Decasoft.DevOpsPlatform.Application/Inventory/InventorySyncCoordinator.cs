using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>A failed scan deletes nothing, and the other resource groups still run.</summary>
public sealed partial class InventorySyncCoordinator(IBackgroundOperationRunner runner, ILogger<InventorySyncCoordinator> logger)
{
    public const int BatchSize = 500;

    /// <summary>
    /// Removal comes after the scans so a group that replaced another already has its rows when the guard counts what stays.
    /// Retention comes last and runs even when the run couldn't be marked finished: it keeps every record of runs after the
    /// latest finished one.
    /// </summary>
    public async Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IReadOnlyList<ResourceGroupScope> scopes, TimeSpan scanRetention, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentOutOfRangeException.ThrowIfLessThan(scanRetention, InventoryRetention.MinimumKeep);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scanRetention, InventoryRetention.MaximumKeep);

        var creationKey = Guid.NewGuid();
        var run = await runner.RunAsync<InventoryRuns, InventoryRunStarted>((runs, ct) => runs.StartAsync(creationKey, ct), cancellationToken).ConfigureAwait(false);
        var outcomes = await SyncAsync(scopes, run.InventoryRunId, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await RemoveUnconfiguredGroupsAsync(scopes, run.InventoryRunId, cancellationToken).ConfigureAwait(false);
        await FinishRunAsync(run, cancellationToken).ConfigureAwait(false);
        await DeleteExpiredAsync(scanRetention, cancellationToken).ConfigureAwait(false);
        return outcomes;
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

    /// <summary>Scans without a run record and without the removal step: a test seam, never called by the job.</summary>
    internal Task<IReadOnlyList<InventoryScanOutcome>> SyncAsync(IReadOnlyList<ResourceGroupScope> scopes, CancellationToken cancellationToken) =>
        SyncAsync(scopes, inventoryRunId: null, cancellationToken);

    private async Task<IReadOnlyList<InventoryScanOutcome>> SyncAsync(IReadOnlyList<ResourceGroupScope> scopes, int? inventoryRunId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var outcomes = new List<InventoryScanOutcome>(scopes.Count);
        foreach (var scope in scopes)
        {
            // The host is stopping: don't start another group. A scan cut off midway stays Running and deletes nothing.
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await SyncOneAsync(scope, inventoryRunId, cancellationToken).ConfigureAwait(false));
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

    private async Task<InventoryScanOutcome> SyncOneAsync(ResourceGroupScope scope, int? inventoryRunId, CancellationToken cancellationToken)
    {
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
            seen = await runner.RunAsync<InventoryScanner, int>((scanner, ct) => WriteBatchesAsync(scanner, scanId, scope, ct), cancellationToken).ConfigureAwait(false);
            var removed = await runner.RunAsync<InventorySync, int>((sync, ct) => sync.CompleteAsync(scanId, scope, seen, ct), cancellationToken).ConfigureAwait(false);
            return new InventoryScanOutcome(scope, scanId, Succeeded: true, seen, removed);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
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

    private async Task<int> WriteBatchesAsync(InventoryScanner scanner, int scanId, ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        var seen = 0;
        var batch = new List<InventoryResource>(BatchSize);
        await foreach (var resource in scanner.ScanAsync(scope, cancellationToken).ConfigureAwait(false))
        {
            batch.Add(resource);
            if (batch.Count == BatchSize)
            {
                seen += await FlushAsync(batch, scanId, scope, cancellationToken).ConfigureAwait(false);
            }
        }

        seen += await FlushAsync(batch, scanId, scope, cancellationToken).ConfigureAwait(false);
        return seen;
    }

    private async Task<int> FlushAsync(List<InventoryResource> batch, int scanId, ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
        {
            return 0;
        }

        var copy = batch.ToArray();
        batch.Clear();
        var result = await runner.RunAsync<InventorySync, InventoryBatchResult>((sync, ct) => sync.ApplyBatchAsync(scanId, scope, copy, ct), cancellationToken).ConfigureAwait(false);
        if (result.Skipped > 0)
        {
            LogSkipped(logger, scope.ResourceGroupName, result.Skipped);
        }

        // Skipped resources exist in Azure too, so they count as seen.
        return result.Added + result.Updated + result.Skipped;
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory of resource group {ResourceGroup} removed: it is no longer in Inventory:ResourceGroups; {Count} rows deleted.")]
    private static partial void LogUnconfiguredGroupRemoved(ILogger logger, string resourceGroup, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing resource groups no longer in Inventory:ResourceGroups was refused with {ErrorCode}; nothing was deleted.")]
    private static partial void LogUnconfiguredRemovalRefused(ILogger logger, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing resource groups no longer in Inventory:ResourceGroups failed with {ErrorType}; nothing was deleted.")]
    private static partial void LogUnconfiguredRemovalFailed(ILogger logger, string errorType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory run {RunId} could not be marked finished: {ErrorType}; the page keeps judging the previous finished run.")]
    private static partial void LogRunNotFinished(ILogger logger, int runId, string errorType);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory retention deleted {ScansDeleted} scan records and {RunsDeleted} runs older than {RetentionDays} days.")]
    private static partial void LogExpiredDeleted(ILogger logger, int scansDeleted, int runsDeleted, double retentionDays);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory retention failed with {ErrorType}; what it didn't delete is deleted after the next run.")]
    private static partial void LogExpiredNotDeleted(ILogger logger, string errorType);
}

public sealed record InventoryScanOutcome(ResourceGroupScope Scope, int? ScanId, bool Succeeded, int ItemsSeen, int ItemsRemoved);
