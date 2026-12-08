namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>
/// Long-polls <c>claim</c> and runs each turn it gets, one at a time (docs/23 §6.2). The claim key stays the same until a
/// reply arrives, so a lost reply is answered again with the same lease. Each claim and its turn run in a scope of their own.
/// </summary>
internal sealed partial class AgentWorker(IServiceScopeFactory scopes, AgentPromptStamp stamp, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<AgentWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The MCP listener's address is known only once the server is up, and every turn needs it.
        await WhenStartedAsync(stoppingToken).ConfigureAwait(false);
        var claimKey = Guid.NewGuid();
        var backoff = FirstBackoff;
        while (!stoppingToken.IsCancellationRequested)
        {
            using var scope = scopes.CreateScope();
            var api = scope.ServiceProvider.GetRequiredService<InternalAgentApiClient>();
            ClaimedTurn? turn;
            try
            {
                turn = await api.ClaimAsync(new ClaimBody(claimKey, stamp.Version, stamp.Bytes, FallbackModels: null), stoppingToken).ConfigureAwait(false);
                claimKey = Guid.NewGuid();
                backoff = FirstBackoff;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (InternalApiRefusalException refusal)
            {
                LogClaimRefused(logger, refusal.Code, (int)refusal.Status);
                backoff = await WaitAsync(backoff, stoppingToken).ConfigureAwait(false);
                continue;
            }
            catch (Exception error) when (error is HttpRequestException or TimeoutException or Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException)
            {
                LogClaimFailed(logger, error.GetType().Name);
                backoff = await WaitAsync(backoff, stoppingToken).ConfigureAwait(false);
                continue;
            }

            if (turn is not null)
            {
                LogClaimed(logger, turn.TurnId, turn.Attempt);
                await scope.ServiceProvider.GetRequiredService<AgentTurnRunner>().RunAsync(turn, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task WhenStartedAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await started.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
    }

    private async Task<TimeSpan> WaitAsync(TimeSpan backoff, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(backoff, time, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        return backoff * 2 > MaxBackoff ? MaxBackoff : backoff * 2;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Claimed turn {TurnId}, attempt {Attempt}.")]
    private static partial void LogClaimed(ILogger logger, int turnId, int attempt);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The Web host refused the claim with {Code} ({Status}); trying again later.")]
    private static partial void LogClaimRefused(ILogger logger, string code, int status);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The claim failed with {ErrorType}; trying again later. Is the Web host running, and is Azure CLI signed in?")]
    private static partial void LogClaimFailed(ILogger logger, string errorType);
}
