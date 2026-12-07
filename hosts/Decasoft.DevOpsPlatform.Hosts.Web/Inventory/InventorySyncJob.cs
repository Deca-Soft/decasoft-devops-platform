using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Inventory;

// Every instance and slot runs this loop; the job lease lets one run at a time (docs/17, "Background jobs restarting or
// overlapping"). They must share Inventory:ResourceGroups: each run removes the groups that no environment maps and its own
// configuration lacks.
internal sealed partial class InventorySyncJob(
    InventorySyncCoordinator coordinator,
    IInventoryRunPublisher runEvents,
    IOptions<InventorySyncOptions> options,
    TimeProvider time,
    ILogger<InventorySyncJob> logger) : BackgroundService, IInventorySyncTrigger
{
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public void RequestScan() => _requests.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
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
                var result = await RunOnceAsync(settings.ScanRetention, leaseTiming, stoppingToken).ConfigureAwait(false);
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

                // Not while a retry is due: a page waiting for the scan it asked for would stop waiting before it ran.
                if (retry is null && !stoppingToken.IsCancellationRequested)
                {
                    var ran = result is null or { End: InventoryRunEnd.Ran or InventoryRunEnd.NothingToScan };
                    // A request made during an attempt that couldn't run is still to come; saying it couldn't run would be false.
                    if (ran || !_requests.Reader.TryPeek(out _))
                    {
                        runEvents.PublishRunEnded(ran ? InventoryRunEndKind.Ran : InventoryRunEndKind.CouldNotRun);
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

    private async Task<InventoryRunResult?> RunOnceAsync(TimeSpan scanRetention, JobLeaseTiming leaseTiming, CancellationToken stoppingToken)
    {
        try
        {
            var result = await coordinator.RunAsync(scanRetention, leaseTiming, stoppingToken).ConfigureAwait(false);
            if (result.End == InventoryRunEnd.Ran)
            {
                var succeeded = result.Outcomes.Count(o => o.Succeeded);
                LogScanFinished(logger, succeeded, result.Outcomes.Count);
            }
            else if (result is { End: InventoryRunEnd.NothingToScan, NotGroupNames: [_, ..] notGroupNames })
            {
                LogNothingScannable(logger, NameAFew(notGroupNames));
            }
            else if (result.End == InventoryRunEnd.NothingToScan)
            {
                LogNothingToScan(logger);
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

    private static string NameAFew(IReadOnlyList<string> names) =>
        names.Count <= NamedMax ? string.Join(", ", names) : $"{string.Join(", ", names.Take(NamedMax))} and {names.Count - NamedMax} more";

    private const int NamedMax = 5;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inventory sync found nothing it can scan: environments map only names Azure never gives a resource group ({ResourceGroups}), and Inventory:ResourceGroups lists none.")]
    private static partial void LogNothingScannable(ILogger logger, string resourceGroups);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync did not run ({End}); it tries once more at {RetryAtUtc}.")]
    private static partial void LogWillRetry(ILogger logger, InventoryRunEnd end, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync did not run ({End}) on its retry; the next tick runs it.")]
    private static partial void LogRetryGaveUp(ILogger logger, InventoryRunEnd end);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync found nothing to scan: no project has an environment and Inventory:ResourceGroups lists no resource group.")]
    private static partial void LogNothingToScan(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inventory sync finished: {Succeeded} of {Total} resource groups scanned.")]
    private static partial void LogScanFinished(ILogger logger, int succeeded, int total);

    [LoggerMessage(Level = LogLevel.Error, Message = "Inventory sync stopped with {ErrorType}; it runs again on the next tick.")]
    private static partial void LogScanCrashed(ILogger logger, string errorType);
}
