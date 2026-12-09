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

// No timer and no poll, so an idle free-tier or serverless database can pause; when a pass runs and is retried is in docs/17
// ("A second lease: the preview job").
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
        RequestRun();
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
                var isRetry = !request.IsCompleted;
                _requests.Reader.TryRead(out _);
                CancelRetry();
                var (result, crash) = await RunOnceAsync(leaseTiming, stoppingToken).ConfigureAwait(false);
                if (RetryAt(result, crash, isRetry, leaseTiming) is { } retryAt)
                {
                    // At least a second: a lease released between the attempt and the read reports a time already past.
                    var delay = TimeSpan.FromTicks(Math.Max((retryAt - time.GetUtcNow()).Ticks, TimeSpan.FromSeconds(1).Ticks));
                    retryCancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    retry = Task.Delay(delay, time, retryCancel.Token);
                    LogRetry(result, crash, retryAt);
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

    private DateTimeOffset? RetryAt(PreviewPassResult? result, string? crash, bool isRetry, JobLeaseTiming leaseTiming)
    {
        var now = time.GetUtcNow();
        if (crash is not null)
        {
            if (isRetry)
            {
                LogPassCrashed(logger, crash);
                return null;
            }

            return now + leaseTiming.RenewAfter;
        }

        return result switch
        {
            { End: PreviewPassEnd.LeaseHeldElsewhere, RetryAtUtc: { } heldUntil } when heldUntil < now + leaseTiming.RenewAfter => heldUntil,
            { End: PreviewPassEnd.LeaseHeldElsewhere } => now + leaseTiming.RenewAfter,
            { RetryAtUtc: { } at } => at,
            _ => null,
        };
    }

    // Written once the retry's timer exists, so whoever acts on the line finds the retry already scheduled.
    private void LogRetry(PreviewPassResult? result, string? crash, DateTimeOffset retryAt)
    {
        if (crash is not null)
        {
            LogCrashedWillRetry(logger, crash, retryAt);
        }
        else if (result is { End: PreviewPassEnd.Ran, FollowsDeployment: true })
        {
            LogFollowsDeployment(logger, retryAt);
        }
        else if (result is { End: PreviewPassEnd.Ran })
        {
            LogRunsAtFirstExpiry(logger, retryAt);
        }
        else if (result is not null)
        {
            LogWillRetry(logger, result.End, retryAt);
        }
    }

    private async Task<(PreviewPassResult? Result, string? Crash)> RunOnceAsync(JobLeaseTiming leaseTiming, CancellationToken stoppingToken)
    {
        try
        {
            return (await worker.RunAsync(leaseTiming, stoppingToken).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return (null, null);
        }
#pragma warning disable CA1031 // A background job must survive any failure; a retry, the next request or the next start runs the pass again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            return (null, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview job did not finish its pass ({End}); it tries again at {RetryAtUtc}.")]
    private static partial void LogWillRetry(ILogger logger, PreviewPassEnd end, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview job left previews it could not take or finish; it runs again when the first expires, at {RetryAtUtc}.")]
    private static partial void LogRunsAtFirstExpiry(ILogger logger, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Preview job follows a platform run; it steps it again at {RetryAtUtc}.")]
    private static partial void LogFollowsDeployment(ILogger logger, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview job stopped with {ErrorType}; it tries once more at {RetryAtUtc}.")]
    private static partial void LogCrashedWillRetry(ILogger logger, string errorType, DateTimeOffset retryAtUtc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview job stopped with {ErrorType}; open previews run at the next request, or read as not finished once they expire.")]
    private static partial void LogPassCrashed(ILogger logger, string errorType);
}
