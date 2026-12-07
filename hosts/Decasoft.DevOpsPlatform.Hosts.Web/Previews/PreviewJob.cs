using System.Threading.Channels;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Previews;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Previews;

internal sealed class PreviewJobOptions
{
    public const string SectionName = "Previews";

    // How long another process waits for a pass whose process died; a what-if call is held to half of it.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);

    public TimeSpan LeaseRenewAfter { get; set; } = TimeSpan.FromMinutes(1);
}

internal sealed class PreviewJobOptionsValidator : IValidateOptions<PreviewJobOptions>
{
    public ValidateOptionsResult Validate(string? name, PreviewJobOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.LeaseDuration < JobLeaseTiming.MinimumDuration || options.LeaseDuration > JobLeaseTiming.MaximumDuration)
        {
            return ValidateOptionsResult.Fail("Previews:LeaseDuration must be from 1 minute to 1 day.");
        }

        if (options.LeaseRenewAfter < JobLeaseTiming.MinimumRenewAfter || options.LeaseRenewAfter > options.LeaseDuration / 2)
        {
            return ValidateOptionsResult.Fail("Previews:LeaseRenewAfter must be at least 5 seconds and at most half of Previews:LeaseDuration.");
        }

        return ValidateOptionsResult.Success;
    }
}

// No timer and no poll: a pass runs only when this process queues a preview, or once more when the lease was held. An idle
// database is never woken, so a free-tier or serverless one can pause. Every instance runs this loop; the lease lets one pass
// run at a time, and a pass takes every run still queued, whichever process queued it.
internal sealed partial class PreviewJob(
    PreviewWorker worker,
    IOptions<PreviewJobOptions> options,
    TimeProvider time,
    ILogger<PreviewJob> logger) : BackgroundService, IPreviewQueueTrigger
{
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public void RequestRun() => _requests.Writer.TryWrite(true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var leaseTiming = new JobLeaseTiming(settings.LeaseDuration, settings.LeaseRenewAfter);
        var request = _requests.Reader.WaitToReadAsync(stoppingToken).AsTask();
        CancellationTokenSource? retryCancel = null;
        Task? retry = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var winner = retry is null ? request : await Task.WhenAny(request, retry).ConfigureAwait(false);
                if (winner == request)
                {
                    if (!await request.ConfigureAwait(false))
                    {
                        return;
                    }
                }
                else if (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                // A request that arrived meanwhile, and a pending retry, are merged into this pass.
                _requests.Reader.TryRead(out _);
                CancelRetry();
                if (await RunOnceAsync(leaseTiming, stoppingToken).ConfigureAwait(false) is { RetryAtUtc: { } retryAt } result)
                {
                    // At least a second: a lease released between the attempt and the read reports a time already past.
                    var delay = TimeSpan.FromTicks(Math.Max((retryAt - time.GetUtcNow()).Ticks, TimeSpan.FromSeconds(1).Ticks));
                    retryCancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    retry = Task.Delay(delay, time, retryCancel.Token);
                    LogWillRetry(logger, result.End, retryAt);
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

    private async Task<PreviewPassResult?> RunOnceAsync(JobLeaseTiming leaseTiming, CancellationToken stoppingToken)
    {
        try
        {
            return await worker.RunAsync(leaseTiming, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A background job must survive any failure; the next queued preview runs the pass again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogPassCrashed(logger, error.GetType().Name);
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview job did not finish its pass ({End}); it tries once more at {RetryAtUtc}.")]
    private static partial void LogWillRetry(ILogger logger, PreviewPassEnd end, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview job stopped with {ErrorType}; queued previews run at the next request, or read as failed once they expire.")]
    private static partial void LogPassCrashed(ILogger logger, string errorType);
}
