using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Inventory;

/// <summary>
/// Runs the inventory sync on a timer and when someone presses "Scan now". One scan at a time: requests that
/// arrive while one is queued or running are merged (a channel of capacity 1 that drops extra requests).
/// Runs in this host for now; with more than one Web instance it moves to its own job host with a lease
/// (docs/17, "Background jobs restarting or overlapping").
/// </summary>
internal sealed partial class InventorySyncJob(
    InventorySyncCoordinator coordinator,
    IOptions<InventorySyncOptions> options,
    TimeProvider time,
    ILogger<InventorySyncJob> logger) : BackgroundService, IInventorySyncTrigger
{
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public bool IsConfigured => options.Value.ResourceGroups.Count > 0;

    public void RequestScan()
    {
        if (IsConfigured)
        {
            _requests.Writer.TryWrite(true);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!IsConfigured)
        {
            LogNotConfigured(logger);
            return;
        }

        var scopes = settings.ToScopes();
        if (settings.ScanOnStart)
        {
            RequestScan();
        }

        using var timer = new PeriodicTimer(settings.Interval, time);
        // Both waits live across iterations: only the one that finished is replaced, so no waits pile up.
        var tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
        var request = _requests.Reader.WaitToReadAsync(stoppingToken).AsTask();
        while (!stoppingToken.IsCancellationRequested)
        {
            var winner = await Task.WhenAny(tick, request).ConfigureAwait(false);
            if (winner == tick)
            {
                if (!await tick.ConfigureAwait(false))
                {
                    return;
                }

                tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
            }
            else if (!await request.ConfigureAwait(false))
            {
                return;
            }

            // A request that arrived meanwhile is merged into this run.
            _requests.Reader.TryRead(out _);
            await RunOnceAsync(scopes, stoppingToken).ConfigureAwait(false);

            if (request.IsCompleted)
            {
                request = _requests.Reader.WaitToReadAsync(stoppingToken).AsTask();
            }
        }
    }

    private async Task RunOnceAsync(IReadOnlyList<Application.Azure.ResourceGroupScope> scopes, CancellationToken stoppingToken)
    {
        try
        {
            var outcomes = await coordinator.SyncAsync(scopes, stoppingToken).ConfigureAwait(false);
            var succeeded = outcomes.Count(o => o.Succeeded);
            LogScanFinished(logger, succeeded, outcomes.Count);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is stopping.
        }
#pragma warning disable CA1031 // A background job must survive any failure and try again on the next tick.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogScanCrashed(logger, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync is idle: no resource group is configured in Inventory:ResourceGroups.")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync finished: {Succeeded} of {Total} resource groups scanned.")]
    private static partial void LogScanFinished(ILogger logger, int succeeded, int total);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory sync stopped with {ErrorType}; it runs again on the next tick.")]
    private static partial void LogScanCrashed(ILogger logger, string errorType);
}
