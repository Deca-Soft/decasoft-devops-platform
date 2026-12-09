using System.Net;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>How a turn the model stopped ends on the Web host, and the code it ends with.</summary>
internal sealed record TurnOutcome(string Outcome, string? ErrorCode);

/// <summary>
/// Runs one claimed turn (docs/23 §6.2): the heartbeat beside the model, each message through <c>reserve</c> and
/// <c>complete</c>, each tool call through the Web host, then <c>finish</c>. A turn this worker can no longer prove it
/// holds, or one stopped by the host shutting down, is left to its lease, so another claim resumes it (invariant 17).
/// </summary>
internal sealed partial class AgentTurnRunner(InternalAgentApiClient api, IAgentModel model, IReviewModel reviewer, IOptions<AgentLimits> limits, TimeProvider time, ILogger<AgentTurnRunner> logger)
{
    /// <summary>Consecutive failed heartbeats after which the worker can no longer prove it holds the lease.</summary>
    public const int MaxHeartbeatFailures = 3;

    /// <summary>The heartbeat also carries Stop to the worker, so it beats this often even when the lease could wait longer.</summary>
    public static readonly TimeSpan StopCheckEvery = TimeSpan.FromSeconds(5);

    public async Task RunAsync(ClaimedTurn turn, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(turn);
        if (turn.Kind == ReviewKind)
        {
            await RunReviewAsync(turn, stopping).ConfigureAwait(false);
            return;
        }

        var start = TurnPrompt.Build(turn.Messages, turn.OlderMessages);
        var state = new TurnState(start.FirstSequence, start.LastSequence);
        using var deadline = new CancellationTokenSource(Remaining(turn), time);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        using var heartbeatStop = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(turn, state, run, heartbeatStop.Token);
        var sink = new Sink(api, logger, turn, state, run);
        ModelTurnEnding? ending = null;
        try
        {
            // The first model call is reserved before the engine starts, so its output tokens are the reserved ones.
            if (await sink.ReserveAsync(state.NextSequence, run.Token).ConfigureAwait(false) is { } maxTokens)
            {
                ending = await model.RunTurnAsync(new ModelTurnInput(start.Prompt, maxTokens), sink, run.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A model engine failure must end the turn as failed, never stop the worker.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogModelThrew(logger, turn.TurnId, error.GetType().Name);

            // The Web host could not be reached: like a lost heartbeat, the lease decides, with no further write.
            state.LeaseLost |= IsCallFailure(error);
        }
        finally
        {
            await heartbeatStop.CancelAsync().ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }

        if (Outcome(state, ending, deadline.IsCancellationRequested, stopping.IsCancellationRequested) is { } outcome)
        {
            await FinishAsync(turn, outcome).ConfigureAwait(false);
        }
    }

    private const string ReviewKind = nameof(AgentTurnKind.Review);

    /// <summary>
    /// A submit-check step (docs/23 §4.4): one reserved model call on the claim's input, under the heartbeat and the deadline.
    /// Its <c>complete</c> ends the turn on the Web host; every other ending goes through <c>finish</c>.
    /// </summary>
    private async Task RunReviewAsync(ClaimedTurn turn, CancellationToken stopping)
    {
        var state = new TurnState(nextSequence: 1, lastSequence: 0);
        if (turn.ReviewInput is not { } input || !Enum.TryParse<ReviewerRole>(turn.ReviewerRole, ignoreCase: false, out var role))
        {
            state.FailureCode = turn.ReviewInputError ?? ReviewErrorCodes.VersionUnreadable;
            await FinishAsync(turn, Outcome(state, null, deadlinePassed: false, hostStopping: false)!).ConfigureAwait(false);
            return;
        }

        using var deadline = new CancellationTokenSource(Remaining(turn), time);
        using var run = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        using var heartbeatStop = new CancellationTokenSource();
        var heartbeat = HeartbeatAsync(turn, state, run, heartbeatStop.Token);
        var sink = new Sink(api, logger, turn, state, run);
        try
        {
            if (await sink.ReserveAsync(state.NextSequence, run.Token).ConfigureAwait(false) is { } maxTokens)
            {
                var result = await reviewer.RunReviewAsync(new ReviewModelInput(role, input, maxTokens), run.Token).ConfigureAwait(false);
                if (result is { Ending: ModelTurnEnding.Completed, Output: { } output }
                    && await sink.OnMessageAsync(new ModelMessage(output, result.Usage, StopReason: null, result.ServedModel), run.Token).ConfigureAwait(false))
                {
                    return;
                }

                state.FailureCode = result.Ending switch
                {
                    ModelTurnEnding.Busy => AgentErrors.Busy,
                    ModelTurnEnding.CredentialRejected => AgentErrors.CredentialRejected,
                    _ => ReviewErrorCodes.OutputMissing,
                };
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // A model engine failure must end the step as failed, never stop the worker.
        catch (Exception error)
#pragma warning restore CA1031
        {
            LogModelThrew(logger, turn.TurnId, error.GetType().Name);
            state.LeaseLost |= IsCallFailure(error);
            state.FailureCode = ReviewErrorCodes.OutputMissing;
        }
        finally
        {
            await heartbeatStop.CancelAsync().ConfigureAwait(false);
            await heartbeat.ConfigureAwait(false);
        }

        if (Outcome(state, null, deadline.IsCancellationRequested, stopping.IsCancellationRequested) is { } outcome)
        {
            await FinishAsync(turn, outcome).ConfigureAwait(false);
        }
    }

    /// <returns>Null when this worker must not finish the turn: the Web host ended it, the lease is gone, or the host is stopping.</returns>
    internal static TurnOutcome? Outcome(TurnState state, ModelTurnEnding? ending, bool deadlinePassed, bool hostStopping)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.EndedByWebHost || state.LeaseLost)
        {
            return null;
        }

        if (state.CancelRequested)
        {
            return new(nameof(AgentTurnStatus.Cancelled), null);
        }

        if (deadlinePassed || state.TimedOut)
        {
            return new(nameof(AgentTurnStatus.TimedOut), null);
        }

        if (hostStopping)
        {
            return null;
        }

        if (state.LimitReached)
        {
            return Failed(AgentErrors.LimitRefused);
        }

        if (state.FailureCode is { } failure)
        {
            return Failed(failure);
        }

        return ending switch
        {
            ModelTurnEnding.Completed => new(nameof(AgentTurnStatus.Completed), null),
            ModelTurnEnding.Refused => new(nameof(AgentTurnStatus.Refused), null),
            ModelTurnEnding.TooLong => Failed(AgentErrors.ReplyTooLong),
            ModelTurnEnding.Busy => Failed(AgentErrors.Busy),
            ModelTurnEnding.CredentialRejected => Failed(AgentErrors.CredentialRejected),
            _ => Failed(AgentErrors.ModelFailed),
        };

        static TurnOutcome Failed(string code) => new(nameof(AgentTurnStatus.Failed), code);
    }

    private TimeSpan Remaining(ClaimedTurn turn)
    {
        var left = turn.DeadlineUtc - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.FromMilliseconds(1);
    }

    private async Task HeartbeatAsync(ClaimedTurn turn, TurnState state, CancellationTokenSource run, CancellationToken stop)
    {
        var failures = 0;
        var every = limits.Value.LeaseRenewAfter < StopCheckEvery ? limits.Value.LeaseRenewAfter : StopCheckEvery;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(every, time, stop).ConfigureAwait(false);
                var answer = await api.HeartbeatAsync(turn, stop).ConfigureAwait(false);
                failures = 0;
                if (!answer.Renewed || answer.CancelRequested)
                {
                    state.CancelRequested |= answer.CancelRequested && answer.Renewed;
                    state.LeaseLost |= !answer.Renewed;
                    await run.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (InternalApiRefusalException)
            {
                state.LeaseLost = true;
                await run.CancelAsync().ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (IsCallFailure(error))
            {
                if (++failures >= MaxHeartbeatFailures)
                {
                    LogHeartbeatLost(logger, turn.TurnId, error.GetType().Name);
                    state.LeaseLost = true;
                    await run.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
#pragma warning disable CA1031 // A heartbeat that dies unseen would leave the model running on a lease nobody renews.
            catch (Exception error)
#pragma warning restore CA1031
            {
                LogHeartbeatLost(logger, turn.TurnId, error.GetType().Name);
                state.LeaseLost = true;
                await run.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }

    /// <summary>A call that failed on the way: the network, a deadline, the Layer 1 token, or an answer that isn't the API's.</summary>
    internal static bool IsCallFailure(Exception error) =>
        error is HttpRequestException or TimeoutException or System.Text.Json.JsonException
            or Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException;

    private async Task FinishAsync(ClaimedTurn turn, TurnOutcome outcome)
    {
        try
        {
            using var timeout = new CancellationTokenSource(InternalAgentApiClient.CallTimeout * 3, time);
            var finished = await api.FinishAsync(turn, new FinishBody(outcome.Outcome, outcome.ErrorCode, RefusalCategory: null), timeout.Token).ConfigureAwait(false);
            LogFinished(logger, turn.TurnId, finished.Status, finished.ErrorCode ?? "none");
        }
        catch (Exception error) when (error is InternalApiRefusalException or OperationCanceledException || IsCallFailure(error))
        {
            LogFinishFailed(logger, turn.TurnId, (error as InternalApiRefusalException)?.Code ?? error.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Turn {TurnId} finished as {Status} ({Code}).")]
    private static partial void LogFinished(ILogger logger, int turnId, string status, string code);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Turn {TurnId} could not be finished ({Reason}); its lease decides what happens next.")]
    private static partial void LogFinishFailed(ILogger logger, int turnId, string reason);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Turn {TurnId}: the heartbeat failed ({ErrorType}); the worker stops it without another write.")]
    private static partial void LogHeartbeatLost(ILogger logger, int turnId, string errorType);

    [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "The model engine failed turn {TurnId} with {ErrorType}.")]
    private static partial void LogModelThrew(ILogger logger, int turnId, string errorType);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Turn {TurnId}: the Web host refused a call with {Code}.")]
    private static partial void LogRefused(ILogger logger, int turnId, string code);

    internal sealed class TurnState(int nextSequence, int lastSequence)
    {
        public int NextSequence { get; set; } = nextSequence;

        public int LastSequence { get; set; } = lastSequence;

        public bool CancelRequested { get; set; }

        public bool LeaseLost { get; set; }

        public bool TimedOut { get; set; }

        public bool LimitReached { get; set; }

        public bool EndedByWebHost { get; set; }

        /// <summary>The code a review step fails with when its model gave no output to complete.</summary>
        public string? FailureCode { get; set; }

        /// <summary>The model call already reserved before the engine started; its message is not reserved again.</summary>
        public int? Reserved { get; set; }
    }

    private sealed class Sink(InternalAgentApiClient api, ILogger logger, ClaimedTurn turn, TurnState state, CancellationTokenSource run) : IModelTurnSink
    {
        /// <returns>The call's output tokens, or null when the Web host refused it.</returns>
        public async Task<int?> ReserveAsync(int sequence, CancellationToken cancellationToken)
        {
            try
            {
                var reserved = await api.ReserveAsync(turn, sequence, turn.Attempt, state.LastSequence, cancellationToken).ConfigureAwait(false);
                state.LastSequence = Math.Max(state.LastSequence, reserved.Messages.Count == 0 ? 0 : reserved.Messages[^1].Sequence);
                state.Reserved = sequence;
                return reserved.MaxTokens;
            }
            catch (InternalApiRefusalException refusal)
            {
                LogRefused(logger, turn.TurnId, refusal.Code);
                Record(refusal);
                return null;
            }
        }

        public async Task<bool> OnMessageAsync(ModelMessage message, CancellationToken cancellationToken)
        {
            var sequence = state.NextSequence;
            if (state.Reserved != sequence && await ReserveAsync(sequence, cancellationToken).ConfigureAwait(false) is null)
            {
                return false;
            }

            try
            {
                var completed = await api.CompleteAsync(
                    turn, sequence, turn.Attempt, new CompleteBody("assistant", message.Content, message.Usage, message.StopReason, message.ServedModel), cancellationToken).ConfigureAwait(false);
                state.NextSequence = sequence + 1;
                state.LastSequence = Math.Max(state.LastSequence, completed.Sequence);
                state.EndedByWebHost = completed.Withheld;
                return !completed.Withheld;
            }
            catch (InternalApiRefusalException refusal)
            {
                LogRefused(logger, turn.TurnId, refusal.Code);
                Record(refusal);
                return false;
            }
        }

        public async Task<ToolOutcome> CallToolAsync(string toolUseId, CancellationToken cancellationToken)
        {
            try
            {
                var answer = await api.CallToolAsync(turn, toolUseId, cancellationToken).ConfigureAwait(false);
                return new ToolOutcome(answer.Content, answer.IsError);
            }
            catch (InternalApiRefusalException refusal)
            {
                LogRefused(logger, turn.TurnId, refusal.Code);
                Record(refusal);
                await run.CancelAsync().ConfigureAwait(false);
                return new ToolOutcome(System.Text.Json.JsonSerializer.Serialize(new { error = new { code = refusal.Code } }), IsError: true);
            }
        }

        private void Record(InternalApiRefusalException refusal)
        {
            switch (refusal.Code)
            {
                case AgentErrors.LimitRefused:
                    state.LimitReached = true;
                    break;
                case AgentErrors.TurnTimedOut:
                    state.TimedOut = true;
                    break;
                case AgentErrors.StopRequested:
                    state.CancelRequested = true;
                    break;
                default:
                    // A 403, 404 or 409 (lost or expired lease, rejected ticket, ended session) leaves the turn to the Web host;
                    // any other refusal ends it as failed.
                    state.LeaseLost |= refusal.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict;
                    break;
            }
        }
    }
}
