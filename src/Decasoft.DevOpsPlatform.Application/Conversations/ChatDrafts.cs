using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <param name="DraftVersion">The draft version the panel showed: a newer one refuses the action (docs/23 §13).</param>
public sealed record ConfirmDraftTargetCommand(Guid ConversationPublicId, int DraftVersion, int ResourceRef);

/// <param name="DraftVersion">The draft version the panel showed.</param>
public sealed record SaveDraftCommand(Guid ConversationPublicId, int DraftVersion);

/// <param name="CreationKey">Created by the page once per click: a retried command finds the conversation its first attempt made.</param>
/// <param name="VersionNumber">The request's version number the page showed: a newer one refuses the start.</param>
public sealed record StartDraftForRequestCommand(Guid CreationKey, int ChangeRequestId, int VersionNumber);

internal sealed record OwnedDraft(int Id, int DraftVersion, string? DraftJson, int? ChangeRequestId, int? RequestVersionCount);

internal sealed record DraftEnvironment(int Id, string Name, Guid SubscriptionId, string ResourceGroup);

/// <summary>The person's confirmation of a draft's target (docs/23 §4.2): a platform button, never a tool.</summary>
public sealed class ChatDraftTargets(IConversationRepository conversations, IAuditEntryRepository audit, IUnitOfWork unitOfWork, IActionGuard guard, ICurrentUser user, TimeProvider time)
{
    /// <exception cref="DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/> for a conversation the person doesn't own; <see cref="DraftErrorCodes.VersionConflict"/>
    /// when the draft changed since the panel showed it; <see cref="DraftErrorCodes.TargetNotFound"/>; <see cref="DraftErrorCodes.TurnActive"/> while the assistant answers.
    /// </exception>
    public async Task ConfirmTargetAsync(ConfirmDraftTargetCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        var id = await conversations.GetOwnedAsync(command.ConversationPublicId, actor, c => (int?)c.Id, cancellationToken).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
        var key = AgentMessageGate.DerivedKey(command.ConversationPublicId, $"target_confirmed/{command.DraftVersion}/{command.ResourceRef}");
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // The key names this conversation, draft version and target, which only the owner confirms.
                if (await audit.ExistsAsync(key, ct).ConfigureAwait(false))
                {
                    return;
                }

                await TurnRunning.DemandNoneAsync(conversations, id, ct).ConfigureAwait(false);
                var conversation = await conversations.GetForUpdateAsync(id, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                var now = time.GetUtcNow();
                if (conversation.ConfirmDraftTarget(command.DraftVersion, command.ResourceRef, actor, now))
                {
                    audit.Add(AgentAuditEntries.TargetConfirmed(key, actor, id, command.DraftVersion, command.ResourceRef, now));
                }
            },
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The person saves the conversation's draft as a request version (docs/23 §6.1): through the form's own path (create, add a
/// version, queue its preview), with their roles, Entra re-read and the stack name check, never by the agent.
/// </summary>
public sealed class ChatDraftRequests(
    ChangeRequestDrafts drafts, RequestPreviews previews, IConversationRepository conversations, IProjectEnvironmentRepository environments, IUnitOfWork unitOfWork, IActionGuard guard, ICurrentUser user)
{
    /// <returns>The request's id.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/>; <see cref="DraftErrorCodes.NoDraft"/>; <see cref="DraftErrorCodes.VersionConflict"/>;
    /// <see cref="DraftErrorCodes.TargetsUnconfirmed"/> until the person confirmed every target; <see cref="DraftErrorCodes.TurnActive"/> while the assistant answers;
    /// <see cref="DraftErrorCodes.RequestEditedElsewhere"/> when the request has a version the draft was not based on; any refusal of
    /// <see cref="ChangeRequestDrafts.CreateAsync"/>, <see cref="ChangeRequestDrafts.AddVersionAsync(AddRequestVersionCommand, DeploymentInputs, StackSettings, CancellationToken)"/>
    /// and <see cref="RequestPreviews.QueueAsync"/>.
    /// </exception>
    public async Task<int> SaveDraftAsync(SaveDraftCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        var own = await conversations.GetOwnedAsync(command.ConversationPublicId, actor, c => new OwnedDraft(c.Id, c.DraftVersion, c.DraftJson, c.DraftChangeRequestId, c.DraftRequestVersionCount), cancellationToken)
            .ConfigureAwait(false) ?? throw Conversation.NotFoundError();
        await TurnRunning.DemandNoneAsync(conversations, own.Id, cancellationToken).ConfigureAwait(false);
        if (own.DraftVersion != command.DraftVersion)
        {
            throw Conversation.DraftVersionConflictError();
        }

        var draft = ConversationDraft.Read(own.DraftJson) ?? throw Conversation.NoDraftError();
        if (draft.Saved is { } saved && saved.DraftVersion == command.DraftVersion)
        {
            return saved.ChangeRequestId;
        }

        if (!draft.AllTargetsConfirmed)
        {
            throw new DomainException(DraftErrorCodes.TargetsUnconfirmed, DomainErrorKind.Rule, "Every target is confirmed by the person before the draft is saved (docs/09 §6).");
        }

        var environment = (await environments.ListInProjectsAsync([draft.ProjectId], e => new DraftEnvironment(e.Id, e.Name, e.SubscriptionId, e.ResourceGroup), cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(e => e.Id == draft.EnvironmentId) ?? throw ChangeRequest.EnvironmentNotFoundError();
        var blueprint = BlueprintRegistry.Find(draft.BlueprintKey, draft.BlueprintVersion)
            ?? throw new DomainException(Domain.Deployments.DeploymentErrorCodes.BlueprintUnknown, DomainErrorKind.NotFound, "No blueprint has that key.");
        var values = draft.Parameters.ToDictionary(p => p.Name, p => (string?)p.Value, StringComparer.Ordinal);
        var requestId = own.ChangeRequestId ?? await drafts.CreateAsync(
            new CreateChangeRequestCommand(Key(command, "create"), environment.Id, blueprint.Key, values.GetValueOrDefault(blueprint.InstanceField) ?? string.Empty, ChangeRequestOrigin.Assistant),
            async (created, _, ct) =>
            {
                var conversation = await conversations.GetForUpdateAsync(own.Id, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                conversation.BindDraftRequest(created, versionCount: 0, actor);
            },
            cancellationToken).ConfigureAwait(false);

        var inputs = new DeploymentInputs(
            blueprint.Key, blueprint.Version, draft.ProjectKey, environment.Id, environment.Name, ResourceGroupScope.Create(environment.SubscriptionId, environment.ResourceGroup), requestId, values);
        var settings = BlueprintRegistry.StackSettingsFor(blueprint.Key, blueprint.Version);
        var current = (await drafts.GetAsync(requestId, cancellationToken).ConfigureAwait(false)).Summary;
        var basedOnCurrent = current.VersionCount == (own.RequestVersionCount ?? 0);
        // -1 matches no Version: AddVersion still returns the version this save's key added before it stopped, and refuses any other.
        var expected = basedOnCurrent ? current.Version : -1;
        var provenance = draft.Parameters.ToDictionary(p => p.Name, p => Provenance(p.Source), StringComparer.Ordinal);
        int number;
        try
        {
            number = await drafts.AddVersionAsync(new AddRequestVersionCommand(Key(command, "version"), requestId, expected), inputs, settings, provenance, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DomainException exception) when (!basedOnCurrent && exception.Code == ChangeRequestErrorCodes.VersionConflict)
        {
            throw new DomainException(
                DraftErrorCodes.RequestEditedElsewhere, DomainErrorKind.Conflict, "The request has a version this conversation did not make: Create v2 with the assistant on the request bases the draft on it.");
        }

        await previews.QueueAsync(new QueuePreviewCommand(requestId, number, Key(command, "preview")), inputs, settings, cancellationToken).ConfigureAwait(false);

        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                var conversation = await conversations.GetForUpdateAsync(own.Id, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                conversation.RecordDraftSaved(command.DraftVersion, requestId, number, actor);
            },
            cancellationToken).ConfigureAwait(false);
        return requestId;
    }

    public static ParameterProvenance Provenance(DraftValueSource source) => source switch
    {
        DraftValueSource.EditedByRequester => ParameterProvenance.Person,
        DraftValueSource.BlueprintDefault => ParameterProvenance.BlueprintDefault,
        _ => ParameterProvenance.Assistant,
    };

    // One key per step and draft version: a repeated click finds what its first attempt stored, step by step.
    private static Guid Key(SaveDraftCommand command, string step) => AgentMessageGate.DerivedKey(command.ConversationPublicId, $"save/{command.DraftVersion}/{step}");
}

/// <summary>
/// "Create v2 with the assistant" from the request (docs/23 §6.1): the requester's own conversation proposes the request's next
/// version. The requester's open conversation bound to the request is continued; otherwise a new one starts, bound to it.
/// </summary>
public sealed class ChatDraftStarts(IConversationRepository conversations, IChangeRequestRepository requests, IUnitOfWork unitOfWork, IActionGuard guard, IVisibleScopeResolver visibility, ICurrentUser user, TimeProvider time)
{
    /// <summary>The statuses <see cref="ChangeRequest.AddVersion"/> takes a new version from.</summary>
    public static readonly IReadOnlyList<ChangeRequestStatus> Statuses = [ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved];

    /// <summary>Whether the request is offered "Create v2 with the assistant": an assistant-drafted request in a status that takes a version.</summary>
    public static bool Offered(ChangeRequestSummaryDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Origin == ChangeRequestOrigin.Assistant && Statuses.Contains(request.Status);
    }

    /// <returns>The conversation's public id.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/> also for a request outside the person's scope;
    /// <see cref="ChangeRequestErrorCodes.NotRequester"/> for anyone but its requester; <see cref="ChangeRequestErrorCodes.NotAllowedInStatus"/>;
    /// <see cref="Domain.Reviews.ReviewErrorCodes.NotDraftedByAssistant"/> for a request made in the form; <see cref="ChangeRequestErrorCodes.VersionConflict"/>
    /// when the request has another version number than the page showed.
    /// </exception>
    public async Task<Guid> StartAsync(StartDraftForRequestCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        var request = await requests.GetVisibleAsync(command.ChangeRequestId, visibility.ResolveRequests(roles), r => new StartFacts(r.RequesterUserId, r.Status, r.Origin, r.VersionCount), cancellationToken)
            .ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (request.RequesterUserId != actor)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotRequester, DomainErrorKind.Forbidden, "Only the person who made a request changes it.");
        }

        if (!Statuses.Contains(request.Status))
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "A new version is made only of a draft, submitted or approved request.");
        }

        if (request.Origin != ChangeRequestOrigin.Assistant)
        {
            throw new DomainException(Domain.Reviews.ReviewErrorCodes.NotDraftedByAssistant, DomainErrorKind.Rule, "Only a request the assistant drafted takes a version from the assistant.");
        }

        if (request.VersionCount != command.VersionNumber)
        {
            throw new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
        }

        Guid? publicId = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // A retry after a commit whose answer was lost finds the conversation the first attempt started, open and bound.
                publicId = await conversations.FindOpenForRequestAsync(actor, command.ChangeRequestId, ct).ConfigureAwait(false);
                if (publicId is null)
                {
                    var conversation = Conversation.StartForRequest(command.CreationKey, actor, command.ChangeRequestId, request.VersionCount, time.GetUtcNow());
                    conversations.Add(conversation);
                    publicId = conversation.PublicId;
                    return;
                }

                var id = await conversations.GetOwnedAsync(publicId.Value, actor, c => (int?)c.Id, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                var continued = await conversations.GetForUpdateAsync(id, ct).ConfigureAwait(false) ?? throw Conversation.NotFoundError();
                continued.BindDraftRequest(command.ChangeRequestId, request.VersionCount, actor);
            },
            cancellationToken).ConfigureAwait(false);
        return publicId ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private sealed record StartFacts(int RequesterUserId, ChangeRequestStatus Status, ChangeRequestOrigin Origin, int VersionCount);
}

internal sealed record LatestTurnState(AgentTurnKind Kind, AgentTurnStatus Status);

/// <summary>
/// Panel writes wait for the conversation's active turn (docs/23 §6.1): a chat turn may propose a new draft meanwhile, and while the
/// submit check is not finished its next step's turn is active (§4.4).
/// </summary>
internal static class TurnRunning
{
    // A conversation has one active turn at most, and none starts while it is active, so the newest turn is the active one.
    public static async Task DemandNoneAsync(IConversationRepository conversations, int conversationId, CancellationToken cancellationToken)
    {
        var latest = await conversations.GetLatestTurnAsync(conversationId, t => new LatestTurnState(t.Kind, t.Status), cancellationToken).ConfigureAwait(false);
        if (latest is not { Status: AgentTurnStatus.Queued or AgentTurnStatus.Running })
        {
            return;
        }

        throw latest.Kind == AgentTurnKind.Review
            ? AgentErrors.ReviewRunningError()
            : new DomainException(DraftErrorCodes.TurnActive, DomainErrorKind.Conflict, "Wait for the assistant to finish, then save.");
    }
}
