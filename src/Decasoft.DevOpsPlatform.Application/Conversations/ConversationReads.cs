using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record ConversationMessageDto(int Sequence, MessageRole Role, MessageOrigin Origin, string ContentJson, bool InContext, DateTimeOffset CreatedAtUtc);

/// <param name="Messages">
/// In sequence order, after the sequence asked for: at most <see cref="ConversationMessage.ReadMaxCount"/>, and at most
/// <see cref="ConversationMessage.ReadMaxContentLength"/> characters of content.
/// </param>
public sealed record ConversationDto(
    Guid PublicId, ConversationStatus Status, int? DraftChangeRequestId, DateTimeOffset LastActivityUtc, int Version,
    IReadOnlyList<ConversationMessageDto> Messages, bool MoreMessages);

public sealed record ChatTurnDto(int TurnId, AgentTurnStatus Status, string? ErrorCode, bool CancelRequested, DateTimeOffset CreatedAtUtc);

/// <param name="ConversationId">What the chat's push names the conversation by; never shown.</param>
public sealed record ChatStateDto(int ConversationId, ConversationStatus Status, ChatTurnDto? LatestTurn);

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
        var lengths = await conversations.ListOwnedMessageLengthsAsync(
            conversation.ConversationId, ownerUserId, afterSequence, ConversationMessage.ReadMaxCount + 1, cancellationToken).ConfigureAwait(false);
        var (count, more) = FitPage(lengths);
        var messages = count == 0
            ? []
            : await conversations.ListOwnedMessagesAsync(
                conversation.ConversationId, ownerUserId, afterSequence, lengths[count - 1].Sequence, count, ConversationProjections.Message, cancellationToken).ConfigureAwait(false);

        return new ConversationDto(
            conversation.PublicId,
            conversation.Status,
            conversation.DraftChangeRequestId,
            conversation.LastActivityUtc,
            conversation.Version,
            messages,
            more);
    }

    /// <summary>The conversation's state and its newest turn, for the owner's chat (docs/23 §13).</summary>
    /// <exception cref="Domain.Common.DomainException">As <see cref="GetAsync"/>.</exception>
    public async Task<ChatStateDto> GetChatStateAsync(Guid publicId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadOwnConversations);
        var conversation = await conversations.GetOwnedAsync(publicId, user.UserId, ConversationProjections.Header, cancellationToken).ConfigureAwait(false)
            ?? throw Conversation.NotFoundError();
        var latest = await conversations.GetLatestTurnAsync(
            conversation.ConversationId, t => new ChatTurnDto(t.Id, t.Status, t.ErrorCode, t.CancelRequested, t.CreatedAtUtc), cancellationToken).ConfigureAwait(false);
        return new ChatStateDto(conversation.ConversationId, conversation.Status, latest);
    }

    // The first message always counts, so a page never comes back empty while messages follow.
    private static (int Count, bool More) FitPage(IReadOnlyList<MessageLength> lengths)
    {
        long content = 0;
        for (var index = 0; index < lengths.Count; index++)
        {
            content += lengths[index].ContentLength;
            if (index == ConversationMessage.ReadMaxCount || (index > 0 && content > ConversationMessage.ReadMaxContentLength))
            {
                return (index, true);
            }
        }

        return (lengths.Count, false);
    }
}
