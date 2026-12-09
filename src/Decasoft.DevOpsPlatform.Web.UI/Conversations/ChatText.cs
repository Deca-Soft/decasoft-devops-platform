using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Web.UI.Conversations;

/// <summary>A message bar of the chat: its text and whether it is an error.</summary>
public sealed record ChatNotice(string Text, bool IsError);

/// <summary>The chat's fixed English text for each turn outcome and refusal (docs/23 §12, §13).</summary>
public static class ChatText
{
    /// <summary>How long a message may wait for the Agents host before the page says it may not be running (docs/23 §12).</summary>
    public static readonly TimeSpan QueuedAlertAfter = TimeSpan.FromSeconds(60);

    public const string Waiting = "Waiting for the assistant…";

    public const string Answering = "The assistant is answering…";

    public const string NotPickedUp = "The assistant hasn't picked up your message yet. It may not be running right now; you can wait, or use the form.";

    /// <summary>Why a conversation takes no new message; null for an open one.</summary>
    public static ChatNotice? NotOpen(ConversationStatus status) => status switch
    {
        ConversationStatus.Open => null,
        ConversationStatus.ReadOnly => new("This conversation started with an earlier version of the assistant, so it can only be read now. Start a new conversation to go on.", IsError: false),
        _ => new("This conversation is closed. Start a new conversation to go on.", IsError: false),
    };

    /// <summary>How a finished turn reads; null for a reply that completed.</summary>
    public static ChatNotice? Ended(ChatTurnDto turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        return turn.Status switch
        {
            AgentTurnStatus.Completed => null,
            AgentTurnStatus.Cancelled => new("You stopped this reply.", IsError: false),
            AgentTurnStatus.Refused => new("The assistant can't help with that request. Rephrase it, or ask DevOps.", IsError: false),
            AgentTurnStatus.TimedOut => new("The assistant ran out of time for this message. Send it again, or ask a narrower question.", IsError: true),
            AgentTurnStatus.Interrupted => new("The reply wasn't finished. Send your message again.", IsError: true),
            AgentTurnStatus.LimitReached => new(LimitReached, IsError: true),
            _ => new(Failed(turn.ErrorCode), IsError: true),
        };
    }

    /// <summary>A refused Send or Stop.</summary>
    public static string Refused(string code) => code switch
    {
        AgentErrors.TurnActive => "The assistant is already answering in another tab. Wait for it to finish.",
        AgentErrors.ReviewRunning => "The draft is being checked. Wait for the check to finish.",
        AgentErrors.LimitRefused => LimitReached,
        AgentErrors.SecretBlocked => "Your message looks like it holds a password, key or other secret, so it wasn't sent. Remove it and send again.",
        AgentErrors.MessageScanTooLong or AgentErrors.MessageScanOutOfTime => "The check for secrets in your message couldn't finish. Shorten it and send again.",
        AgentErrors.MessageEmpty => "Type a message first.",
        AgentErrors.Disabled => "The assistant is off right now. Use the form instead.",
        AgentErrors.PromptVersionRetired => "This conversation started with an earlier version of the assistant. Start a new conversation.",
        AgentErrors.ConversationClosed => "This conversation is closed. Start a new conversation.",
        ConversationErrorCodes.NotFound => "This conversation doesn't exist, or it isn't yours. Start a new conversation.",
        AuthErrorCodes.Forbidden => "You don't have permission to chat with the assistant.",
        _ => "Your message couldn't be sent. Try again in a moment.",
    };

    private const string LimitReached = "This message or conversation reached its limit. Start a new conversation, or ask a narrower question.";

    private static string Failed(string? code) => code switch
    {
        AgentErrors.Busy => "The assistant is busy. Try again in a minute.",
        AgentErrors.CredentialRejected => "The assistant's sign-in to Claude was refused. Tell whoever runs the assistant.",
        AgentErrors.ReplyTooLong => "The reply was too long. Ask a narrower question.",
        AgentErrors.LimitRefused => LimitReached,
        AgentErrors.OutputWithheld or AgentErrors.OutputScanTooLong or AgentErrors.OutputScanOutOfTime => "The reply was withheld because it looked like it held a secret.",
        AuthErrorCodes.SessionEnded => "Your session ended while the assistant was answering. Sign in again.",
        AgentErrors.TurnAbandoned => "The reply couldn't be finished. Send your message again.",
        _ => "The assistant couldn't finish this reply. Send your message again.",
    };
}
