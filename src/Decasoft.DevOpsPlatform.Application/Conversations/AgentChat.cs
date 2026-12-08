using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="ConversationPublicId">Null for the first message, which starts the conversation.</param>
/// <param name="CreationKey">Created by the page once per message: a repeat stores nothing more and answers the same.</param>
public sealed record SendMessage(Guid? ConversationPublicId, Guid CreationKey, string Text);

public sealed record MessageSent(Guid ConversationPublicId, int TurnId);

/// <summary>Send and Stop (docs/23 §6.2 steps 1 and 4), run by the circuit runner for the conversation's owner only.</summary>
public sealed class AgentChat(
    IConversationRepository conversations, IUnitOfWork unitOfWork, IActionGuard guard, ICurrentUser user, AgentNewTurnCheck newTurn, AgentMessageGate gate, TimeProvider time)
{
    /// <summary>Stores the person's message and queues the turn that answers it, in one transaction.</summary>
    /// <exception cref="DomainException">
    /// <see cref="AuthErrorCodes.Forbidden"/>; <see cref="ConversationErrorCodes.NotFound"/> for a conversation the person doesn't
    /// own; the refusals of <see cref="AgentNewTurnCheck"/> and <see cref="AgentMessageGate"/>; <see cref="AgentErrors.TurnActive"/>
    /// while the conversation is answering; <see cref="AgentErrors.LimitRefused"/> past the conversation's message limit.
    /// </exception>
    public async Task<MessageSent> SendAsync(SendMessage command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.Chat, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Text);
        if (command.CreationKey == Guid.Empty)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A message needs its creation key.");
        }

        // The kill switch first: while it is off nothing is stored, not even a refusal of the text.
        await newTurn.DemandAsync(promptVersion: null, cancellationToken).ConfigureAwait(false);
        var ownerUserId = user.UserId;
        int? conversationId = null;
        if (command.ConversationPublicId is { } publicId)
        {
            conversationId = (await conversations.GetOwnedAsync(publicId, ownerUserId, ConversationProjections.Header, cancellationToken).ConfigureAwait(false)
                ?? throw Conversation.NotFoundError()).ConversationId;
        }

        var contentJson = await gate.CheckUserTextAsync(command.CreationKey, conversationId, command.Text, cancellationToken).ConfigureAwait(false);
        var turnKey = AgentMessageGate.DerivedKey(command.CreationKey, "turn");
        try
        {
            var sent = await StoreAsync(command, turnKey, contentJson, SignInRoles.From(roles), cancellationToken).ConfigureAwait(false);
            newTurn.Queued();
            return sent;
        }
        catch (DomainException error) when (error.Code == AgentErrors.LimitRefused)
        {
            await gate.RefuseOverLimitAsync(command.CreationKey, conversationId, AgentErrors.UserMessagesLimit, cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            if (await conversations.FindSendAsync(command.CreationKey, turnKey, cancellationToken).ConfigureAwait(false) is { } used)
            {
                return SameSend(used, ownerUserId);
            }

            // Another tab's Send won the race for the conversation.
            if (command.ConversationPublicId is { } racedId && await conversations.HasActiveTurnAsync(racedId, cancellationToken).ConfigureAwait(false))
            {
                throw AgentErrors.TurnActiveError();
            }

            throw;
        }
    }

    /// <summary>Asks the answering turn to stop; the worker learns it from its next heartbeat.</summary>
    /// <returns>True when the turn was asked now; false when it had finished or was asked already.</returns>
    /// <exception cref="DomainException"><see cref="AuthErrorCodes.Forbidden"/>; <see cref="ConversationErrorCodes.NotFound"/> for a conversation the person doesn't own.</exception>
    public async Task<bool> StopAsync(Guid conversationPublicId, int turnId, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.Chat, cancellationToken).ConfigureAwait(false);
        var conversation = await conversations.GetOwnedAsync(conversationPublicId, user.UserId, ConversationProjections.Header, cancellationToken).ConfigureAwait(false)
            ?? throw Conversation.NotFoundError();
        return await conversations.RequestStopAsync(turnId, conversation.ConversationId, cancellationToken).ConfigureAwait(false) == 1;
    }

    private async Task<MessageSent> StoreAsync(SendMessage command, Guid turnKey, string contentJson, UserRoles senderRoles, CancellationToken cancellationToken)
    {
        var limits = gate.Limits;
        var ownerUserId = user.UserId;
        MessageSent? sent = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                sent = null;
                if (await conversations.FindSendAsync(command.CreationKey, turnKey, ct).ConfigureAwait(false) is { } used)
                {
                    sent = SameSend(used, ownerUserId);
                    return;
                }

                var now = time.GetUtcNow();
                Conversation conversation;
                var lastSequence = 0;
                if (command.ConversationPublicId is { } publicId)
                {
                    var target = await conversations.GetOwnedForSendAsync(publicId, ownerUserId, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                    await newTurn.DemandAsync(target.Conversation.PromptVersion, ct).ConfigureAwait(false);
                    target.Conversation.AcceptUserMessage(target.UserMessages, limits.MaxUserMessages, target.AnswerActive, now);
                    conversation = target.Conversation;
                    lastSequence = target.LastSequence;
                }
                else
                {
                    conversation = Conversation.Start(AgentMessageGate.DerivedKey(command.CreationKey, "conversation"), ownerUserId, now);
                    conversations.Add(conversation);
                    // The message and the turn need the conversation's id; the transaction keeps all three or none.
                    await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                }

                conversations.AddMessage(ConversationMessage.Record(command.CreationKey, conversation.Id, lastSequence + 1, MessageRole.User, MessageOrigin.UserTyped, contentJson, inContext: true, now));
                var turn = AgentTurn.QueueChat(turnKey, conversation.Id, now + limits.MessageDeadline, now, senderRoles, user.SessionIssuedAtUtc);
                conversations.AddTurn(turn);
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                sent = new MessageSent(conversation.PublicId, turn.Id);
            },
            cancellationToken).ConfigureAwait(false);
        return sent ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private static MessageSent SameSend(SendKeyUse used, int ownerUserId) =>
        used is { Origin: MessageOrigin.UserTyped, TurnId: { } turnId } && used.OwnerUserId == ownerUserId
            ? new MessageSent(used.ConversationPublicId, turnId)
            : throw AgentErrors.CreationKeyInUseError();
}
