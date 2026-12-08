using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Jobs;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Hosts.Web.Jobs;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Conversations;

internal sealed class TranscriptRetentionOptions
{
    public const string SectionName = "Agent";

    /// <summary>How long a conversation is kept after its last activity (docs/23 §11, D3).</summary>
    public TimeSpan TranscriptRetention { get; set; } = TimeSpan.FromDays(365);
}

internal sealed class TranscriptRetentionOptionsValidator : IValidateOptions<TranscriptRetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, TranscriptRetentionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var retention = options.TranscriptRetention;
        return retention.Ticks % TimeSpan.TicksPerDay != 0
            || retention.TotalDays < Conversation.MinimumRetentionDays
            || retention.TotalDays > Conversation.MaximumRetentionDays
            ? ValidateOptionsResult.Fail("Agent:TranscriptRetention must be a whole number of days from 90 to 3650.")
            : ValidateOptionsResult.Success;
    }
}

internal sealed class TranscriptRetentionJob(
    TranscriptRetentionWorker worker,
    IOptions<TranscriptRetentionOptions> options,
    TimeProvider time,
    ILogger<TranscriptRetentionJob> logger) : PeriodicJob(time, logger)
{
    // Each step is one procedure call that deletes one conversation, far inside half the lease.
    private static readonly JobLeaseTiming LeaseTiming = new(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(1));

    private readonly int _retentionDays = (int)options.Value.TranscriptRetention.TotalDays;

    protected override string JobName => TranscriptRetentionWorker.LeaseName;

    protected override TimeSpan Interval => TimeSpan.FromDays(1);

    protected override Task RunPassAsync(CancellationToken stoppingToken) => worker.RunAsync(_retentionDays, LeaseTiming, stoppingToken);
}
