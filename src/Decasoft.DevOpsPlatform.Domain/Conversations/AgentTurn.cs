using Decasoft.DevOpsPlatform.Domain.Common;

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

/// <summary>
/// The job row of one answer (docs/23 §6). A conversation has at most one Queued or Running turn, held by a filtered unique
/// index. Lifecycle saves carry <see cref="Version"/>; the claim, the lease renewals, Stop and the per-message counts are single
/// conditional UPDATEs that also raise it (docs/17 "Concurrency").
/// </summary>
public sealed class AgentTurn
{
    public const int ReviewerRoleMaxLength = 32;

    public const int ErrorCodeMaxLength = 64;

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

    /// <summary>A review turn's reviewer prompt version, stamped at its first claim.</summary>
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

    public static AgentTurn QueueChat(Guid creationKey, int conversationId, DateTimeOffset deadlineUtc, DateTimeOffset nowUtc)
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
        };
    }
}
