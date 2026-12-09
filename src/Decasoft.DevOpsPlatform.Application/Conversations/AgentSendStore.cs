using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// The transaction of a Send that passed <see cref="AgentChat"/>'s checks: the person's message and the turn that answers it, or
/// neither. Only <see cref="AgentChat"/> calls it; no page runs it.
/// </summary>
public sealed class AgentSendStore(
    IConversationRepository conversations, IUnitOfWork unitOfWork, ICurrentUser user, AgentNewTurnCheck newTurn, AgentLimits limits, TimeProvider time)
{
    public async Task<MessageSent> StoreAsync(SendMessage command, Guid turnKey, string contentJson, UserRoles senderRoles, CancellationToken cancellationToken)
    {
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
                    if (target.ReviewActive)
                    {
                        throw AgentErrors.ReviewRunningError();
                    }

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

    public static MessageSent SameSend(SendKeyUse used, int ownerUserId) =>
        used is { Origin: MessageOrigin.UserTyped, TurnId: { } turnId } && used.OwnerUserId == ownerUserId
            ? new MessageSent(used.ConversationPublicId, turnId)
            : throw AgentErrors.CreationKeyInUseError();
}
