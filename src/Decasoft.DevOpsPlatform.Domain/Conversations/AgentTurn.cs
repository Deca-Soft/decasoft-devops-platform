using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

public enum AgentTurnKind
{
    Chat = 1,
    Review = 2,
}

/// <summary>
/// TimedOut only when the deadline fired while a worker ran the turn; Interrupted when it passed while none did, since a turn
/// no worker was running is not a failure of the work (CLAUDE.md invariant 17, docs/23 §6).
/// </summary>
public enum AgentTurnStatus
{
    Queued = 1,
    Running = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
    Refused = 6,
    LimitReached = 7,
    TimedOut = 8,
    Interrupted = 9,
}

/// <summary>The job row of one answer (docs/23 §6): at most one Queued or Running turn per conversation, by a filtered unique index.</summary>
public sealed class AgentTurn
{
    public const int ReviewerRoleMaxLength = 32;

    public const int ErrorCodeMaxLength = 64;

    /// <summary>A turn is claimed at most this often; a claim that would pass it fails the turn (docs/23 §6.2 step 5).</summary>
    public const byte MaxAttempts = 2;

    private AgentTurn()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public int ConversationId { get; private set; }

    public AgentTurnKind Kind { get; private set; }

    public int? ChainId { get; private set; }

    public byte? Step { get; private set; }

    public string? ReviewerRole { get; private set; }

    public string? PromptVersion { get; private set; }

    public AgentTurnStatus Status { get; private set; }

    /// <summary>The claim key of the worker that holds the turn.</summary>
    public Guid? LeaseOwner { get; private set; }

    public DateTimeOffset? LeaseExpiresAtUtc { get; private set; }

    public byte Attempt { get; private set; }

    public DateTimeOffset DeadlineUtc { get; private set; }

    public bool CancelRequested { get; private set; }

    public int ModelCalls { get; private set; }

    public int ToolCalls { get; private set; }

    public string? ErrorCode { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public int Version { get; private set; }

    /// <summary>The roles the person's Send acted with, which the turn's ticket carries (docs/23 §3).</summary>
    public UserRoles SenderRoles { get; private set; }

    /// <summary>When the session the person sent from was issued: the ticket is refused once their sessions end after it.</summary>
    public DateTimeOffset? SenderSessionIssuedAtUtc { get; private set; }

    public static AgentTurn QueueChat(
        Guid creationKey, int conversationId, DateTimeOffset deadlineUtc, DateTimeOffset nowUtc, UserRoles senderRoles = UserRoles.None, DateTimeOffset? senderSessionIssuedAtUtc = null)
    {
        if (creationKey == Guid.Empty || conversationId < 1 || deadlineUtc <= nowUtc)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A turn needs its key, its conversation and a deadline after now.");
        }

        return new AgentTurn
        {
            CreationKey = creationKey,
            ConversationId = conversationId,
            Kind = AgentTurnKind.Chat,
            Status = AgentTurnStatus.Queued,
            DeadlineUtc = deadlineUtc.ToUniversalTime(),
            CreatedAtUtc = nowUtc.ToUniversalTime(),
            SenderRoles = senderRoles,
            SenderSessionIssuedAtUtc = senderSessionIssuedAtUtc?.ToUniversalTime(),
        };
    }

    /// <summary>
    /// A reviewer step of the submit check (docs/23 §4.4): on the conversation of the draft it checks, so Send waits for it, with
    /// the session that pressed Submit, which its ticket carries.
    /// </summary>
    public static AgentTurn QueueReview(
        Guid creationKey, int conversationId, int chainId, int step, string reviewerRole, DateTimeOffset deadlineUtc, DateTimeOffset nowUtc, UserRoles senderRoles, DateTimeOffset? senderSessionIssuedAtUtc)
    {
        if (chainId < 1 || step is < 1 or > 3 || string.IsNullOrEmpty(reviewerRole) || reviewerRole.Length > ReviewerRoleMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A review turn needs its chain, a step from 1 to 3 and its reviewer.");
        }

        var turn = QueueChat(creationKey, conversationId, deadlineUtc, nowUtc, senderRoles, senderSessionIssuedAtUtc);
        turn.Kind = AgentTurnKind.Review;
        turn.ChainId = chainId;
        turn.Step = (byte)step;
        turn.ReviewerRole = reviewerRole;
        return turn;
    }

    /// <summary>What the review step's outcome and next step are written from; null for a chat turn.</summary>
    public EndedReviewTurn? ReviewEnd() =>
        Kind == AgentTurnKind.Review && ChainId is { } chainId && Step is { } step
            ? new EndedReviewTurn(chainId, step, PromptVersion, Status, ErrorCode, SenderRoles, SenderSessionIssuedAtUtc)
            : null;

    /// <summary>
    /// Ends the turn its worker ran (docs/23 §6.2). Saved with the <see cref="Version"/> it was loaded with, which every claim,
    /// renewal and Stop raises, so a finish prepared before any of them is a conflict and is read again.
    /// </summary>
    /// <param name="errorCode">
    /// A stable code, required for Failed; for Refused the turn records <see cref="AgentErrors.ModelRefused"/>, for TimedOut
    /// <see cref="AgentErrors.TurnTimedOut"/>.
    /// </param>
    public void Finish(Guid leaseOwner, AgentTurnStatus outcome, string? errorCode)
    {
        if (Status != AgentTurnStatus.Running || LeaseOwner != leaseOwner)
        {
            throw AgentErrors.LeaseLostError();
        }

        if (!IsFinishOutcome(outcome)
            || (outcome == AgentTurnStatus.Failed) != (errorCode is not null)
            || (errorCode is not null && !IsStableCode(errorCode))
            || (outcome == AgentTurnStatus.Cancelled && !CancelRequested))
        {
            throw AgentErrors.FinishInvalidError();
        }

        Status = outcome;
        ErrorCode = StoredCode(outcome, errorCode);
        Version++;
    }

    /// <summary>
    /// Fences a write made for the worker holding the turn, such as a completed model call: raises <see cref="Version"/>, so a
    /// renewal, claim or Stop since the load makes the save a conflict.
    /// </summary>
    public void RecordWork(Guid leaseOwner)
    {
        if (Status != AgentTurnStatus.Running || LeaseOwner != leaseOwner)
        {
            throw AgentErrors.LeaseLostError();
        }

        Version++;
    }

    /// <summary>Whether <see cref="Finish"/> with these values already happened: a repeat changes nothing more.</summary>
    public bool HasFinishedAs(Guid leaseOwner, AgentTurnStatus outcome, string? errorCode) =>
        LeaseOwner == leaseOwner && Status == outcome && IsFinishOutcome(outcome)
        && string.Equals(ErrorCode, StoredCode(outcome, errorCode), StringComparison.Ordinal);

    private static string? StoredCode(AgentTurnStatus outcome, string? errorCode) => outcome switch
    {
        AgentTurnStatus.Refused => AgentErrors.ModelRefused,
        AgentTurnStatus.TimedOut => AgentErrors.TurnTimedOut,
        _ => errorCode,
    };

    private static bool IsFinishOutcome(AgentTurnStatus outcome) =>
        outcome is AgentTurnStatus.Completed or AgentTurnStatus.Cancelled or AgentTurnStatus.Refused or AgentTurnStatus.Failed or AgentTurnStatus.TimedOut;

    // CK_AgentTurns_ErrorCode: [a-z0-9._] only.
    private static bool IsStableCode(string value) =>
        value.Length is > 0 and <= ErrorCodeMaxLength && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_');
}
