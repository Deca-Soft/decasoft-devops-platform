using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="ConversationId">The conversation the panel listens to: the assistant's proposals are published on it.</param>
/// <param name="TurnActive">A turn of the conversation is queued or running: Save draft and Confirm wait for it.</param>
/// <param name="ReviewRunning">The active turn is a step of the submit check, not the assistant's answer.</param>
public sealed record ChatDraftPanelDto(int ConversationId, DraftGetResult Draft, bool TurnActive = false, bool ReviewRunning = false);

internal sealed record OwnedConversationId(int Id);

/// <summary>
/// The proposal panel beside the assistant's chat (docs/23 §13): the conversation's draft as its owner reads it, and the panel's buttons,
/// which <see cref="ChatDraftTargets"/>, <see cref="ChatDraftRequests"/> and <see cref="ChatDraftStarts"/> guard as their first step.
/// </summary>
public sealed class ChatDraftViews(
    DraftsGetTool drafts, IConversationRepository conversations, ICurrentUser user, IAuthorizer authorizer, ChatDraftTargets targets, ChatDraftRequests requests, ChatDraftStarts starts)
{
    /// <exception cref="Domain.Common.DomainException"><see cref="ConversationErrorCodes.NotFound"/> for a conversation that is not the person's.</exception>
    public async Task<ChatDraftPanelDto> GetAsync(Guid conversationPublicId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadOwnDraft);
        var own = await conversations.GetOwnedAsync(conversationPublicId, user.UserId, c => new OwnedConversationId(c.Id), cancellationToken).ConfigureAwait(false)
            ?? throw Conversation.NotFoundError();
        var draft = await drafts.GetAsync(own.Id, user.UserId, cancellationToken).ConfigureAwait(false);
        var latest = await conversations.GetLatestTurnAsync(own.Id, t => new LatestTurnState(t.Kind, t.Status), cancellationToken).ConfigureAwait(false);
        var active = latest is { Status: AgentTurnStatus.Queued or AgentTurnStatus.Running };
        return new ChatDraftPanelDto(own.Id, draft, active, active && latest!.Kind == AgentTurnKind.Review);
    }

    /// <inheritdoc cref="ChatDraftTargets.ConfirmTargetAsync"/>
    public Task ConfirmTargetAsync(ConfirmDraftTargetCommand command, CancellationToken cancellationToken) => targets.ConfirmTargetAsync(command, cancellationToken);

    /// <inheritdoc cref="ChatDraftRequests.SaveDraftAsync"/>
    public Task<int> SaveDraftAsync(SaveDraftCommand command, CancellationToken cancellationToken) => requests.SaveDraftAsync(command, cancellationToken);

    /// <inheritdoc cref="ChatDraftStarts.StartAsync"/>
    public Task<Guid> StartForRequestAsync(StartDraftForRequestCommand command, CancellationToken cancellationToken) => starts.StartAsync(command, cancellationToken);
}
