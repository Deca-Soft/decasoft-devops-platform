using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="ConversationPublicId">Null for the first message, which starts the conversation.</param>
/// <param name="CreationKey">Created by the page once per message: a repeat stores nothing more and answers the same.</param>
public sealed record SendMessage(Guid? ConversationPublicId, Guid CreationKey, string Text);

public sealed record MessageSent(Guid ConversationPublicId, int TurnId);

/// <summary>Send and Stop (docs/23 §6.2 steps 1 and 4), run by the circuit runner for the conversation's owner only.</summary>
public sealed class AgentChat(
    IConversationRepository conversations, IAuthorizer authorizer, IActionGuard guard, ICurrentUser user, AgentNewTurnCheck newTurn, AgentMessageGate gate, AgentSendStore store)
{
    /// <summary>Whether the page offers the message box, by the token's roles; Send and Stop check again.</summary>
    /// <exception cref="DomainException"><see cref="AuthErrorCodes.Forbidden"/> for a reader who may not open their own conversations.</exception>
    public bool MayChat()
    {
        authorizer.Demand(AppAction.ReadOwnConversations);
        return authorizer.IsAllowed(AppAction.Chat);
    }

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
            var sent = await store.StoreAsync(command, turnKey, contentJson, SignInRoles.From(roles), cancellationToken).ConfigureAwait(false);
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
                return AgentSendStore.SameSend(used, ownerUserId);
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
        if (await conversations.RequestStopAsync(turnId, conversation.ConversationId, cancellationToken).ConfigureAwait(false) != 1)
        {
            return false;
        }

        newTurn.Stopped(conversation.ConversationId);
        return true;
    }
}
