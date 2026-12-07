using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Notifications;

internal sealed class NotificationCleanupOptions
{
    public const string SectionName = "NotificationCleanup";

    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    // How long another process waits for a pass whose process died; every batch must end within half of it.
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromMinutes(10);

    public TimeSpan LeaseRenewAfter { get; set; } = TimeSpan.FromMinutes(1);
}

internal sealed class NotificationCleanupOptionsValidator : IValidateOptions<NotificationCleanupOptions>
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromHours(1);

    public static readonly TimeSpan MaximumInterval = TimeSpan.FromDays(7);

    public ValidateOptionsResult Validate(string? name, NotificationCleanupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Interval < MinimumInterval || options.Interval > MaximumInterval)
        {
            return ValidateOptionsResult.Fail("NotificationCleanup:Interval must be from 1 hour to 7 days.");
        }

        if (options.LeaseDuration < JobLeaseTiming.MinimumDuration || options.LeaseDuration > JobLeaseTiming.MaximumDuration)
        {
            return ValidateOptionsResult.Fail("NotificationCleanup:LeaseDuration must be from 1 minute to 1 day.");
        }

        if (options.LeaseRenewAfter < JobLeaseTiming.MinimumRenewAfter || options.LeaseRenewAfter > options.LeaseDuration / 2)
        {
            return ValidateOptionsResult.Fail("NotificationCleanup:LeaseRenewAfter must be at least 5 seconds and at most half of NotificationCleanup:LeaseDuration.");
        }

        return ValidateOptionsResult.Success;
    }
}

// A pass at start as well as each interval: a free-tier host unloaded when idle may never live a whole day, and it starts only
// when someone uses it, so the database is awake anyway.
internal sealed partial class NotificationCleanupJob(
    NotificationCleanupWorker worker,
    IOptions<NotificationCleanupOptions> options,
    TimeProvider time,
    ILogger<NotificationCleanupJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var leaseTiming = new JobLeaseTiming(settings.LeaseDuration, settings.LeaseRenewAfter);
        using var timer = new PeriodicTimer(settings.Interval, time);
        do
        {
            await RunOnceAsync(leaseTiming, stoppingToken).ConfigureAwait(false);
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task RunOnceAsync(JobLeaseTiming leaseTiming, CancellationToken stoppingToken)
    {
        try
        {
            await worker.RunAsync(leaseTiming, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A background job must survive any failure; the next interval runs the pass again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogPassCrashed(logger, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification cleanup stopped with {ErrorType}; the next interval runs it again.")]
    private static partial void LogPassCrashed(ILogger logger, string errorType);
}
