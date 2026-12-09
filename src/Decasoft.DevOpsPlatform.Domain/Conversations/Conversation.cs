using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

public enum ConversationStatus
{
    Open = 1,
    Closed = 2,

    /// <summary>Started with a prompt version that no longer claims turns: readable, but nothing more is sent (docs/23 §6.2).</summary>
    ReadOnly = 3,
}

public static class ConversationErrorCodes
{
    public const string NotFound = "conversations.not_found";
    public const string ReferenceInvalid = "conversations.reference_invalid";
    public const string RetentionOutOfRange = "conversations.retention_out_of_range";
    public const string RetentionDeleteFailed = "conversations.retention_delete_failed";
}

/// <summary>
/// One person's chat with the agent (docs/23 §6). Only its owner reads it in the app, approvers and Admin included (D10);
/// <see cref="PublicId"/> names it in a URL and never replaces that check.
/// </summary>
public sealed class Conversation
{
    public const int CloseReasonMaxLength = 64;

    /// <summary>The counted refusals that close a conversation (docs/23 §12).</summary>
    public const int MaxCountedRefusals = 3;

    public const string RefusalsCloseReason = "refusals";

    public const string SecretInOutputCloseReason = "secret_in_output";

    /// <summary>Why a conversation of a retired prompt version is ReadOnly (docs/23 §6.2 step 6).</summary>
    public const string PromptVersionRetiredCloseReason = "prompt_version_retired";

    /// <summary>The retention procedure refuses anything shorter (docs/23 §11, D3).</summary>
    public const int MinimumRetentionDays = 90;

    public const int MaximumRetentionDays = 3650;

    public const int RetentionListMaxCount = 200;

    public const int BoundToRequestMaxCount = 20;

    private Conversation()
    {
    }

    public int Id { get; private set; }

    public Guid PublicId { get; private set; }

    public Guid CreationKey { get; private set; }

    public int OwnerUserId { get; private set; }

    public int? DraftChangeRequestId { get; private set; }

    /// <summary>
    /// The request's <c>Version</c> the draft builds on, from Create v2 or the last save: Save draft passes it as the expected version, so
    /// an edit made meanwhile in the form is a conflict, never overwritten.
    /// </summary>
    public int? DraftRequestExpectedVersion { get; private set; }

    public ConversationStatus Status { get; private set; }

    public string? CloseReason { get; private set; }

    public string? PromptVersion { get; private set; }

    public int CountedRefusals { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset LastActivityUtc { get; private set; }

    public int Version { get; private set; }

    /// <summary>Raised by every proposal; a person's draft action names the version it was shown (docs/23 §4.2).</summary>
    public int DraftVersion { get; private set; }

    /// <summary>The stored <see cref="ConversationDraft"/>; null until the first proposal.</summary>
    public string? DraftJson { get; private set; }

    public ConversationDraft? Draft => ConversationDraft.Read(DraftJson);

    public static Conversation Start(Guid creationKey, int ownerUserId, DateTimeOffset nowUtc)
    {
        if (creationKey == Guid.Empty || ownerUserId < 1)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A conversation needs its creation key and its owner.");
        }

        var now = nowUtc.ToUniversalTime();
        return new Conversation
        {
            PublicId = Guid.NewGuid(),
            CreationKey = creationKey,
            OwnerUserId = ownerUserId,
            Status = ConversationStatus.Open,
            CreatedAtUtc = now,
            LastActivityUtc = now,
        };
    }

    /// <summary>Takes the owner's next message (docs/23 §6.2 step 1).</summary>
    /// <param name="userMessages">The messages the person typed so far; notices and tool results don't count.</param>
    /// <param name="answerActive">Whether a turn of the conversation is Queued or Running.</param>
    public void AcceptUserMessage(int userMessages, int maxUserMessages, bool answerActive, DateTimeOffset nowUtc)
    {
        if (Status == ConversationStatus.ReadOnly)
        {
            throw AgentErrors.PromptVersionRetiredError();
        }

        if (Status != ConversationStatus.Open)
        {
            throw AgentErrors.ConversationClosedError();
        }

        if (userMessages >= maxUserMessages)
        {
            throw AgentErrors.LimitRefusedError(AgentErrors.UserMessagesLimit);
        }

        if (answerActive)
        {
            throw AgentErrors.TurnActiveError();
        }

        LastActivityUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// Records the model's refusal of a turn (docs/23 §12). Only a counted one moves toward closing the conversation; the caller
    /// decides, and leaves a refusal uncounted when a tool result of that same turn held an <c>untrusted</c> property.
    /// </summary>
    public void RecordRefusal(bool counted, DateTimeOffset nowUtc)
    {
        if (counted)
        {
            CountedRefusals++;
            if (CountedRefusals >= MaxCountedRefusals && Status == ConversationStatus.Open)
            {
                Status = ConversationStatus.Closed;
                CloseReason = RefusalsCloseReason;
            }
        }

        LastActivityUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>A canary reached the model's output, which only the data path can do (docs/23 §9).</summary>
    public void CloseForSecretInOutput(DateTimeOffset nowUtc)
    {
        if (Status == ConversationStatus.Open)
        {
            Status = ConversationStatus.Closed;
            CloseReason = SecretInOutputCloseReason;
        }

        LastActivityUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// "Create v2 with the assistant" (docs/23 §6.1): the requester's own conversation, bound from the start to the request whose
    /// next version it proposes.
    /// </summary>
    /// <param name="requestVersion">The request's <c>Version</c> now: the draft builds on it.</param>
    public static Conversation StartForRequest(Guid creationKey, int ownerUserId, int changeRequestId, int requestVersion, DateTimeOffset nowUtc)
    {
        if (changeRequestId < 1 || requestVersion < 1)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A conversation for a request needs the request.");
        }

        var conversation = Start(creationKey, ownerUserId, nowUtc);
        conversation.DraftChangeRequestId = changeRequestId;
        conversation.DraftRequestExpectedVersion = requestVersion;
        return conversation;
    }

    /// <returns>The new draft version.</returns>
    /// <exception cref="DomainException">
    /// <see cref="DraftErrorCodes.VersionConflict"/> when <paramref name="basedOnDraftVersion"/> is not the current version,
    /// changing nothing; <see cref="AgentErrors.ConversationClosed"/>; <see cref="DraftErrorCodes.Invalid"/>.
    /// </exception>
    public int ProposeDraft(int basedOnDraftVersion, DraftProposal proposal, DateTimeOffset nowUtc)
    {
        RequireOpen();
        RequireDraftVersion(basedOnDraftVersion);
        DraftJson = ConversationDraft.Next(Draft, proposal).Write();
        DraftVersion++;
        LastActivityUtc = nowUtc.ToUniversalTime();
        Version++;
        return DraftVersion;
    }

    /// <summary>The person confirms one target of the draft version they were shown; no tool calls it (docs/23 §4.2).</summary>
    /// <returns>False when the target was already confirmed: nothing changed.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/> for anyone but the owner; <see cref="DraftErrorCodes.VersionConflict"/>;
    /// <see cref="DraftErrorCodes.TargetNotFound"/>; <see cref="AgentErrors.ConversationClosed"/>.
    /// </exception>
    public bool ConfirmDraftTarget(int draftVersion, int resourceRef, int userId, DateTimeOffset nowUtc)
    {
        RequireOwner(userId);
        RequireOpen();
        RequireDraftVersion(draftVersion);
        var draft = Draft ?? throw NoDraftError();
        var confirmed = draft.Confirm(resourceRef, draftVersion, userId);
        if (draft.Targets.Single(t => t.ResourceRef == resourceRef).IsConfirmed)
        {
            return false;
        }

        DraftJson = confirmed.Write();
        LastActivityUtc = nowUtc.ToUniversalTime();
        Version++;
        return true;
    }

    /// <summary>The person saved <paramref name="draftVersion"/> as version <paramref name="requestVersion"/> of the request.</summary>
    /// <exception cref="DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/> for anyone but the owner; <see cref="DraftErrorCodes.VersionConflict"/>;
    /// <see cref="DraftErrorCodes.RequestMismatch"/> for another request than the one the conversation is bound to.
    /// </exception>
    /// <param name="requestVersionAfter">The request's <c>Version</c> once the save added its version: the next save builds on it.</param>
    public void RecordDraftSaved(int draftVersion, int changeRequestId, int requestVersion, int requestVersionAfter, int userId)
    {
        RequireOwner(userId);
        RequireDraftVersion(draftVersion);
        var draft = Draft ?? throw NoDraftError();
        if (DraftChangeRequestId is { } bound && bound != changeRequestId)
        {
            throw new DomainException(DraftErrorCodes.RequestMismatch, DomainErrorKind.Conflict, "The conversation's draft belongs to another request.");
        }

        var saved = new DraftSaved(draftVersion, changeRequestId, requestVersion);
        if (DraftChangeRequestId == changeRequestId && draft.Saved == saved)
        {
            return;
        }

        DraftChangeRequestId = changeRequestId;
        DraftRequestExpectedVersion = requestVersionAfter;
        DraftJson = draft.WithSaved(saved).Write();
        Version++;
    }

    /// <summary>
    /// Binds the draft to a request and bases it on the request's <c>Version</c> now: in the transaction that creates the request (so a
    /// later failed step leaves no unbound request), and when the requester presses Create v2 again.
    /// </summary>
    /// <exception cref="DomainException">
    /// <see cref="ConversationErrorCodes.NotFound"/> for anyone but the owner; <see cref="DraftErrorCodes.RequestMismatch"/> when bound to another request.
    /// </exception>
    public void BindDraftRequest(int changeRequestId, int requestVersion, int userId)
    {
        RequireOwner(userId);
        if (DraftChangeRequestId is { } bound && bound != changeRequestId)
        {
            throw new DomainException(DraftErrorCodes.RequestMismatch, DomainErrorKind.Conflict, "The conversation's draft belongs to another request.");
        }

        if (DraftChangeRequestId == changeRequestId && DraftRequestExpectedVersion == requestVersion)
        {
            return;
        }

        DraftChangeRequestId = changeRequestId;
        DraftRequestExpectedVersion = requestVersion;
        Version++;
    }

    public static DomainException DraftVersionConflictError() =>
        new(DraftErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The draft changed after it was read.");

    public static DomainException NoDraftError() =>
        new(DraftErrorCodes.NoDraft, DomainErrorKind.NotFound, "The conversation has no draft yet.");

    private void RequireOpen()
    {
        if (Status != ConversationStatus.Open)
        {
            throw AgentErrors.ConversationClosedError();
        }
    }

    private void RequireOwner(int userId)
    {
        if (userId != OwnerUserId)
        {
            throw NotFoundError();
        }
    }

    private void RequireDraftVersion(int draftVersion)
    {
        if (draftVersion != DraftVersion)
        {
            throw DraftVersionConflictError();
        }
    }

    /// <summary>The same answer for a conversation that doesn't exist and one the reader doesn't own.</summary>
    public static DomainException NotFoundError() =>
        new(ConversationErrorCodes.NotFound, DomainErrorKind.NotFound, "The conversation doesn't exist.");

    public static DomainException RetentionOutOfRangeError() =>
        new(ConversationErrorCodes.RetentionOutOfRange, DomainErrorKind.Validation, "A transcript is kept from 90 to 3650 days.");
}
