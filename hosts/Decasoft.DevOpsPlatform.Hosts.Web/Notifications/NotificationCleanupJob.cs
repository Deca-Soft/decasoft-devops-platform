using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Application.Notifications;
using Decasoft.DevOpsPlatform.Hosts.Web.Jobs;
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

internal sealed class NotificationCleanupJob(
    NotificationCleanupWorker worker,
    IOptions<NotificationCleanupOptions> options,
    TimeProvider time,
    ILogger<NotificationCleanupJob> logger) : PeriodicJob(time, logger)
{
    private readonly NotificationCleanupOptions _settings = options.Value;

    protected override string JobName => NotificationCleanupWorker.LeaseName;

    protected override TimeSpan Interval => _settings.Interval;

    protected override Task RunPassAsync(CancellationToken stoppingToken) =>
        worker.RunAsync(new JobLeaseTiming(_settings.LeaseDuration, _settings.LeaseRenewAfter), stoppingToken);
}
