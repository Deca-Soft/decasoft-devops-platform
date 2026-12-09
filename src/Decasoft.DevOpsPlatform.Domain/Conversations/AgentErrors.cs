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
    public const string ReviewRunning = "agent.review_running";
    public const string ConversationClosed = "agent.conversation_closed";
    public const string CreationKeyInUse = "agent.creation_key_in_use";
    public const string TurnInterrupted = "agent.turn_interrupted";
    public const string TurnAbandoned = "agent.turn_abandoned";
    public const string TurnTimedOut = "agent.turn_timed_out";
    public const string ModelRefused = "agent.model_refused";
    public const string TicketRejected = "agent.ticket_rejected";
    public const string LeaseLost = "agent.lease_lost";
    public const string FinishInvalid = "agent.finish_invalid";
    public const string LeaseExpired = "agent.lease_expired";
    public const string AppendRefused = "agent.append_refused";
    public const string OutputWithheld = "agent.output_withheld";
    public const string OutputScanTooLong = "agent.output_scan_too_long";
    public const string OutputScanOutOfTime = "agent.output_scan_out_of_time";
    public const string UnknownToolUse = "agent.tool_call.unknown_tool_use";
    public const string UnknownTool = "agent.tool_call.unknown_tool";
    public const string ToolInputInvalid = "agent.tool_call.input_invalid";
    public const string ToolTimedOut = "agent.tool_call.timed_out";
    public const string ToolFailed = "agent.tool_call.failed";
    public const string ToolNotRun = "agent.tool_call.not_run";

    /// <summary>How the Agents host ends a turn the model could not finish (docs/23 §12).</summary>
    public const string Busy = "agent.busy";

    public const string CredentialRejected = "agent.credential_rejected";
    public const string ReplyTooLong = "agent.reply_too_long";
    public const string ModelFailed = "agent.model_failed";

    /// <summary>The person asked the turn to stop: its next reserve or tool call is refused, and the worker finishes it as Cancelled.</summary>
    public const string StopRequested = "agent.stop_requested";

    /// <summary>The result code of a reference outside the caller's visibility and of one that doesn't exist alike (docs/23 §4.2).</summary>
    public const string ToolNotFound = "agent.tool_call.not_found";

    /// <summary>The ledger's outcome of a denial for a reference that exists outside the caller's visibility; only the ledger tells it apart.</summary>
    public const string NotVisibleOutcome = "not_visible";

    public const string NotFoundOutcome = "not_found";

    /// <summary>The limit a <see cref="LimitRefused"/> names in the ledger.</summary>
    public const string MessageCharactersLimit = "message_characters";

    public const string UserMessagesLimit = "user_messages";

    public const string ModelCallsLimit = "model_calls";

    public const string ToolCallsLimit = "tool_calls";

    public static DomainException DisabledError() =>
        new(Disabled, DomainErrorKind.Rule, "The assistant is turned off.");

    public static DomainException PromptVersionRetiredError() =>
        new(PromptVersionRetired, DomainErrorKind.Rule, "This conversation started with an earlier assistant version. Start a new conversation.");

    public static DomainException LimitRefusedError(string limit) =>
        new(LimitRefused, DomainErrorKind.Rule, $"The message is over the chat's limit: {limit}.");

    public static DomainException TurnActiveError() =>
        new(TurnActive, DomainErrorKind.Conflict, "The assistant is already answering in another tab. Wait for it to finish.");

    /// <summary>Send and every panel write while the draft's submit check is not finished (docs/23 §4.4).</summary>
    public static DomainException ReviewRunningError() =>
        new(ReviewRunning, DomainErrorKind.Conflict, "The draft is being checked. Wait for the check to finish.");

    public static DomainException ConversationClosedError() =>
        new(ConversationClosed, DomainErrorKind.Rule, "This conversation is closed. Start a new conversation.");

    public static DomainException CreationKeyInUseError() =>
        new(CreationKeyInUse, DomainErrorKind.Conflict, "That creation key was used for another message.");

    public static DomainException StopRequestedError() =>
        new(StopRequested, DomainErrorKind.Conflict, "The person asked the turn to stop.");

    public static DomainException TicketRejectedError() =>
        new(TicketRejected, DomainErrorKind.Forbidden, "The turn's ticket was refused.");

    /// <summary>The turn is no longer Running under this lease: another worker holds it, or it ended.</summary>
    public static DomainException LeaseLostError() =>
        new(LeaseLost, DomainErrorKind.Conflict, "The turn's lease belongs to another worker, or the turn ended.");

    public static DomainException FinishInvalidError() =>
        new(FinishInvalid, DomainErrorKind.Validation, "A turn ends as Completed, Cancelled after Stop, Refused, Failed with a stable code, or TimedOut.");

    /// <summary>The worker's lease ran out: a reserve or a tool call starts new work only under a valid lease (docs/23 §6.2 step 3).</summary>
    public static DomainException LeaseExpiredError() =>
        new(LeaseExpired, DomainErrorKind.Conflict, "The turn's lease expired.");

    public static DomainException TurnTimedOutError() =>
        new(TurnTimedOut, DomainErrorKind.Rule, "The turn is past its deadline.");

    /// <param name="reason">A stable code for what was refused, such as <c>role</c>; never the content.</param>
    public static DomainException AppendRefusedError(string reason) =>
        new(AppendRefused, DomainErrorKind.Validation, $"The assistant message was refused: {reason}.");

    public static DomainException UnknownToolUseError() =>
        new(UnknownToolUse, DomainErrorKind.NotFound, "No unanswered tool call with that id is in the latest assistant message.");

    public static DomainException MessageEmptyError() =>
        new(MessageEmpty, DomainErrorKind.Validation, "Type a message first.");
}
