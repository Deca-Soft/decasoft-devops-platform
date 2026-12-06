using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Inventory;

// Every instance and slot runs this loop; the job lease lets one run at a time (docs/17, "Background jobs restarting or
// overlapping"). They must share Inventory:ResourceGroups: each run removes the groups its own configuration lacks.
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

    public IReadOnlyList<Application.Azure.ResourceGroupScope> ConfiguredGroups => options.Value.ToScopes();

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
        var leaseTiming = new JobLeaseTiming(settings.LeaseDuration, settings.LeaseRenewAfter);
        if (settings.ScanOnStart)
        {
            RequestScan();
        }

        using var timer = new PeriodicTimer(settings.Interval, time);
        // The waits live across iterations: only the one that finished is replaced, so no waits pile up.
        var tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
        var request = _requests.Reader.WaitToReadAsync(stoppingToken).AsTask();
        CancellationTokenSource? retryCancel = null;
        Task? retry = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var winner = retry is null
                    ? await Task.WhenAny(tick, request).ConfigureAwait(false)
                    : await Task.WhenAny(tick, request, retry).ConfigureAwait(false);
                var isRequest = false;
                var isRetry = winner == retry;
                if (winner == tick)
                {
                    if (!await tick.ConfigureAwait(false))
                    {
                        return;
                    }

                    tick = timer.WaitForNextTickAsync(stoppingToken).AsTask();
                }
                else if (isRetry)
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }
                }
                else if (!await request.ConfigureAwait(false))
                {
                    return;
                }
                else
                {
                    isRequest = true;
                }

                // A request that arrived meanwhile, and a pending retry, are merged into this run.
                _requests.Reader.TryRead(out _);
                CancelRetry();
                var result = await RunOnceAsync(scopes, settings.ScanRetention, leaseTiming, stoppingToken).ConfigureAwait(false);
                if (result is { End: not InventoryRunEnd.Ran, RetryAtUtc: { } retryAt })
                {
                    if (isRetry)
                    {
                        LogRetryGaveUp(logger, result.End);
                    }
                    else if (isRequest || result.End == InventoryRunEnd.LeaseLost)
                    {
                        // At least a second: a lease released between the attempt and the read reports a time already past.
                        var delay = TimeSpan.FromTicks(Math.Max((retryAt - time.GetUtcNow()).Ticks, TimeSpan.FromSeconds(1).Ticks));
                        retryCancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        retry = Task.Delay(delay, time, retryCancel.Token);
                        LogWillRetry(logger, result.End, retryAt);
                    }
                }

                if (request.IsCompleted)
                {
                    request = _requests.Reader.WaitToReadAsync(stoppingToken).AsTask();
                }
            }
        }
        finally
        {
            CancelRetry();
        }

        void CancelRetry()
        {
            retryCancel?.Cancel();
            retryCancel?.Dispose();
            retryCancel = null;
            retry = null;
        }
    }

    private async Task<InventoryRunResult?> RunOnceAsync(IReadOnlyList<Application.Azure.ResourceGroupScope> scopes, TimeSpan scanRetention, JobLeaseTiming leaseTiming, CancellationToken stoppingToken)
    {
        try
        {
            var result = await coordinator.RunAsync(scopes, scanRetention, leaseTiming, stoppingToken).ConfigureAwait(false);
            if (result.End == InventoryRunEnd.Ran)
            {
                var succeeded = result.Outcomes.Count(o => o.Succeeded);
                LogScanFinished(logger, succeeded, result.Outcomes.Count);
            }

            return result;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A background job must survive any failure and try again on the next tick.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogScanCrashed(logger, error.GetType().Name);
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync did not run ({End}); it tries once more at {RetryAtUtc}.")]
    private static partial void LogWillRetry(ILogger logger, InventoryRunEnd end, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync did not run ({End}) on its retry; the next tick runs it.")]
    private static partial void LogRetryGaveUp(ILogger logger, InventoryRunEnd end);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync is idle: no resource group is configured in Inventory:ResourceGroups.")]
    private static partial void LogNotConfigured(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync finished: {Succeeded} of {Total} resource groups scanned.")]
    private static partial void LogScanFinished(ILogger logger, int succeeded, int total);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory sync stopped with {ErrorType}; it runs again on the next tick.")]
    private static partial void LogScanCrashed(ILogger logger, string errorType);
}
