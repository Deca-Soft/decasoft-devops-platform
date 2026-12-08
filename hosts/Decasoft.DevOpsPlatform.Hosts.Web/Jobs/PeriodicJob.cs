namespace Decasoft.DevOpsPlatform.Hosts.Web.Jobs;

/// <summary>
/// A pass at start and then every <see cref="Interval"/>, until the host stops. A pass that throws is logged and the next
/// interval runs it again: a free-tier host unloaded when idle may never live a whole interval, and it starts only when someone
/// uses it, so the database is awake anyway.
/// </summary>
internal abstract partial class PeriodicJob(TimeProvider time, ILogger logger) : BackgroundService
{
    protected abstract string JobName { get; }

    protected abstract TimeSpan Interval { get; }

    protected abstract Task RunPassAsync(CancellationToken stoppingToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            await RunOnceAsync(stoppingToken).ConfigureAwait(false);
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

    private async Task RunOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunPassAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A background job must survive any failure; the next interval runs the pass again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogPassCrashed(logger, JobName, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {JobName} stopped with {ErrorType}; the next interval runs it again.")]
    private static partial void LogPassCrashed(ILogger logger, string jobName, string errorType);
}
