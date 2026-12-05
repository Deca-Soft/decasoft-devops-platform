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

    public async Task<IReadOnlyList<InventoryScanOutcome>> SyncAsync(IReadOnlyList<ResourceGroupScope> scopes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopes);

        var outcomes = new List<InventoryScanOutcome>(scopes.Count);
        foreach (var scope in scopes)
        {
            // The host is stopping: don't start another group. A scan cut off midway stays Running and deletes nothing.
            cancellationToken.ThrowIfCancellationRequested();
            outcomes.Add(await SyncOneAsync(scope, cancellationToken).ConfigureAwait(false));
        }

        return outcomes;
    }

    private async Task<InventoryScanOutcome> SyncOneAsync(ResourceGroupScope scope, CancellationToken cancellationToken)
    {
        var scanId = await runner.RunAsync<InventorySync, int>((sync, ct) => sync.StartAsync(scope, ct), cancellationToken).ConfigureAwait(false);
        var seen = 0;
        try
        {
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
                if (domainError.Kind == DomainErrorKind.Rule)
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

            await runner.RunAsync<InventorySync>((sync, ct) => sync.FailAsync(scanId, seen, failureCode, ct), CancellationToken.None).ConfigureAwait(false);
            return new InventoryScanOutcome(scope, scanId, Succeeded: false, seen, 0);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory scan {ScanId} of resource group {ResourceGroup} failed with {ErrorCode}; nothing was deleted.")]
    private static partial void LogScanFailedWithCode(ILogger logger, string resourceGroup, int scanId, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory of resource group {ResourceGroup}: {Count} resources had values the table can't hold and were skipped.")]
    private static partial void LogSkipped(ILogger logger, string resourceGroup, int count);
}

public sealed record InventoryScanOutcome(ResourceGroupScope Scope, int ScanId, bool Succeeded, int ItemsSeen, int ItemsRemoved);
