using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="ErrorCode">A stable code, required for Failed and refused for every other outcome.</param>
/// <param name="RefusalCategory">For Refused, the API's <c>stop_details.category</c>.</param>
public sealed record FinishTurn(AgentTurnStatus Outcome, string? ErrorCode, string? RefusalCategory);

public sealed record TurnFinished(AgentTurnStatus Status, string? ErrorCode);

/// <summary>
/// Ends a turn its worker ran (docs/23 §6, §12): loaded and saved with its <see cref="AgentTurn.Version"/> under the ticket's
/// lease, and read again after a conflict, at most <see cref="MaxAttempts"/> times. The same finish repeated answers the same.
/// </summary>
public sealed partial class AgentTurnFinish(
    IAgentTurnRepository turns,
    IConversationRepository conversations,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    AgentTurnEnds ends,
    TimeProvider time,
    ILogger<AgentTurnFinish> logger)
{
    /// <summary>As <c>UserSessions.RevokeAllAsync</c>: a renewal between the read and the save is a conflict, and the finish reads again.</summary>
    public const int MaxAttempts = 5;

    /// <exception cref="DomainException">
    /// <see cref="AgentErrors.LeaseLost"/> when the turn ended otherwise or another worker holds it;
    /// <see cref="AgentErrors.FinishInvalid"/> for an outcome the turn can't end with.
    /// </exception>
    public async Task<TurnFinished> FinishAsync(AgentTicket ticket, FinishTurn command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(command);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await FinishOnceAsync(ticket, command, cancellationToken).ConfigureAwait(false);
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.ConcurrencyConflict && attempt < MaxAttempts)
            {
            }
        }
    }

    public Task<TurnFinished> FailAsync(AgentTicket ticket, string errorCode, CancellationToken cancellationToken) =>
        FinishAsync(ticket, new FinishTurn(AgentTurnStatus.Failed, errorCode, RefusalCategory: null), cancellationToken);

    private async Task<TurnFinished> FinishOnceAsync(AgentTicket ticket, FinishTurn command, CancellationToken cancellationToken)
    {
        TurnFinished? finished = null;
        bool? refusalCounted = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                finished = null;
                refusalCounted = null;
                var turn = await turns.GetForUpdateAsync(ticket.TurnId, ct).ConfigureAwait(false);
                if (turn is null || turn.ConversationId != ticket.ConversationId)
                {
                    throw AgentErrors.LeaseLostError();
                }

                if (!turn.HasFinishedAs(ticket.LeaseOwner, command.Outcome, command.ErrorCode))
                {
                    turn.Finish(ticket.LeaseOwner, command.Outcome, command.ErrorCode);

                    // Every outcome closes them, Completed too: a max_tokens stop can leave tool calls the turn never ran.
                    await ends.EndedAsync(new EndedTurn(turn.Id, turn.ConversationId, turn.ReviewEnd()), ct).ConfigureAwait(false);

                    // A reviewer's refusal is the review step's outcome, not the chat's: it never counts toward closing the conversation.
                    if (command.Outcome == AgentTurnStatus.Refused && turn.Kind == AgentTurnKind.Chat)
                    {
                        refusalCounted = await RecordRefusalAsync(ticket, turn, command.RefusalCategory, ct).ConfigureAwait(false);
                    }
                }

                finished = new TurnFinished(turn.Status, turn.ErrorCode);
            },
            cancellationToken).ConfigureAwait(false);
        if (refusalCounted is { } counted)
        {
            LogModelRefused(logger, AgentErrors.ModelRefused, ticket.TurnId, counted);
        }

        return finished ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private async Task<bool> RecordRefusalAsync(AgentTicket ticket, AgentTurn turn, string? category, CancellationToken cancellationToken)
    {
        var conversation = await conversations.GetForUpdateAsync(turn.ConversationId, cancellationToken).ConfigureAwait(false) ?? throw AgentErrors.LeaseLostError();
        var counted = !await turns.HasUntrustedToolResultAsync(turn.Id, cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        conversation.RecordRefusal(counted, now);
        audit.Add(AgentAuditEntries.ModelRefused(
            AgentMessageGate.DerivedKey(turn.CreationKey, AgentAuditEntries.ModelRefusedAction), ticket.UserId, turn.ConversationId, turn.Id, category, counted, now));
        return counted;
    }

    [LoggerMessage(EventId = 2, EventName = "AgentModelRefused", Level = LogLevel.Warning, Message = "{Code}: the model refused turn {TurnId}; counted toward closing the conversation: {Counted}.")]
    private static partial void LogModelRefused(ILogger logger, string code, int turnId, bool counted);
}
