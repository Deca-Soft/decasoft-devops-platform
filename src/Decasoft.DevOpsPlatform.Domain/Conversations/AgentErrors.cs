using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>The chat's refusals (docs/23 §6.2, §9, §10).</summary>
public static class AgentErrors
{
    public const string Disabled = "agent.disabled";
    public const string PromptVersionRetired = "agent.prompt_version_retired";
    public const string LimitRefused = "agent.limit_refused";
    public const string SecretBlocked = "agent.secret_blocked";
    public const string MessageScanTooLong = "agent.message_scan_too_long";
    public const string MessageScanOutOfTime = "agent.message_scan_out_of_time";
    public const string MessageEmpty = "agent.message_empty";
    public const string TurnActive = "agent.turn_active";
    public const string ConversationClosed = "agent.conversation_closed";
    public const string CreationKeyInUse = "agent.creation_key_in_use";

    /// <summary>The limit a <see cref="LimitRefused"/> names in the ledger.</summary>
    public const string MessageCharactersLimit = "message_characters";

    public const string UserMessagesLimit = "user_messages";

    public static DomainException DisabledError() =>
        new(Disabled, DomainErrorKind.Rule, "The assistant is turned off.");

    public static DomainException PromptVersionRetiredError() =>
        new(PromptVersionRetired, DomainErrorKind.Rule, "This conversation started with an earlier assistant version. Start a new conversation.");

    public static DomainException LimitRefusedError(string limit) =>
        new(LimitRefused, DomainErrorKind.Rule, $"The message is over the chat's limit: {limit}.");

    public static DomainException TurnActiveError() =>
        new(TurnActive, DomainErrorKind.Conflict, "The assistant is already answering in another tab. Wait for it to finish.");

    public static DomainException ConversationClosedError() =>
        new(ConversationClosed, DomainErrorKind.Rule, "This conversation is closed. Start a new conversation.");

    public static DomainException CreationKeyInUseError() =>
        new(CreationKeyInUse, DomainErrorKind.Conflict, "That creation key was used for another message.");

    public static DomainException MessageEmptyError() =>
        new(MessageEmpty, DomainErrorKind.Validation, "Type a message first.");
}
