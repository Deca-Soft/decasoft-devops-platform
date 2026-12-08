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

    private Conversation()
    {
    }

    public int Id { get; private set; }

    public Guid PublicId { get; private set; }

    public Guid CreationKey { get; private set; }

    public int OwnerUserId { get; private set; }

    public int? DraftChangeRequestId { get; private set; }

    public ConversationStatus Status { get; private set; }

    public string? CloseReason { get; private set; }

    public string? PromptVersion { get; private set; }

    public int CountedRefusals { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset LastActivityUtc { get; private set; }

    public int Version { get; private set; }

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

    /// <summary>The same answer for a conversation that doesn't exist and one the reader doesn't own.</summary>
    public static DomainException NotFoundError() =>
        new(ConversationErrorCodes.NotFound, DomainErrorKind.NotFound, "The conversation doesn't exist.");

    public static DomainException RetentionOutOfRangeError() =>
        new(ConversationErrorCodes.RetentionOutOfRange, DomainErrorKind.Validation, "A transcript is kept from 90 to 3650 days.");
}
