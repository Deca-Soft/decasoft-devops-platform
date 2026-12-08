using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record ConversationMessageDto(int Sequence, MessageRole Role, MessageOrigin Origin, string ContentJson, bool InContext, DateTimeOffset CreatedAtUtc);

/// <param name="Messages">In sequence order, after the sequence asked for, at most <see cref="ConversationMessage.ReadMaxCount"/>.</param>
/// <param name="MoreMessages">More messages follow the last one listed.</param>
public sealed record ConversationDto(
    Guid PublicId, ConversationStatus Status, int? DraftChangeRequestId, DateTimeOffset LastActivityUtc, int Version,
    IReadOnlyList<ConversationMessageDto> Messages, bool MoreMessages);

/// <summary>
/// The owner's read of a conversation (docs/23 D10). Anyone else, approvers and Admin included, gets the same not-found answer
/// as for a conversation that doesn't exist.
/// </summary>
public sealed class ConversationReads(IConversationRepository conversations, IAuthorizer authorizer, ICurrentUser user)
{
    /// <exception cref="Domain.Common.DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/> for a missing conversation and another person's alike;
    /// <see cref="AuthErrorCodes.Forbidden"/> for a role that may not chat.
    /// </exception>
    public async Task<ConversationDto> GetAsync(Guid publicId, int afterSequence, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadOwnConversations);
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);

        var ownerUserId = user.UserId;
        var conversation = await conversations.GetOwnedAsync(publicId, ownerUserId, ConversationProjections.Header, cancellationToken).ConfigureAwait(false)
            ?? throw Conversation.NotFoundError();
        var messages = await conversations.ListOwnedMessagesAsync(
            conversation.ConversationId, ownerUserId, afterSequence, ConversationMessage.ReadMaxCount + 1, ConversationProjections.Message, cancellationToken).ConfigureAwait(false);

        return new ConversationDto(
            conversation.PublicId,
            conversation.Status,
            conversation.DraftChangeRequestId,
            conversation.LastActivityUtc,
            conversation.Version,
            [.. messages.Take(ConversationMessage.ReadMaxCount)],
            messages.Count > ConversationMessage.ReadMaxCount);
    }
}
