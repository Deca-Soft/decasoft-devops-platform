using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public enum ChatOffer
{
    /// <summary>The person's roles may read their conversations but not chat: the page offers the form only.</summary>
    NotOffered,

    /// <summary>The chat is off, or this host serves no Internal Agent API: the page shows the form alone, as before the chat.</summary>
    Unavailable,

    Available,
}

/// <param name="InternalApiEnabled">Whether this host serves the Internal Agent API, the only way an Agents host reaches a turn.</param>
public sealed record AgentChatAvailability(bool InternalApiEnabled);

/// <summary>
/// Whether the New request page offers the chat (DOP-165, decision of 2026-12-07): the form stays the manual path whenever
/// the chat is off, unreachable, or not the person's. DOP-188 adds the spend stop here.
/// </summary>
public sealed class AgentChatOffers(IAuthorizer authorizer, AgentChat chat, AgentLimits limits, AgentChatAvailability availability)
{
    /// <exception cref="Domain.Common.DomainException"><see cref="AuthErrorCodes.Forbidden"/> for a reader who may not open their own conversations.</exception>
    public ChatOffer Get()
    {
        authorizer.Demand(AppAction.ReadOwnConversations);
        if (!chat.MayChat())
        {
            return ChatOffer.NotOffered;
        }

        return limits.Enabled && availability.InternalApiEnabled ? ChatOffer.Available : ChatOffer.Unavailable;
    }
}
