using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public enum ChatOffer
{
    /// <summary>The person's roles may not chat: the page offers the form only.</summary>
    NotOffered,

    /// <summary>The chat is off, or this host serves no Internal Agent API: the page offers the form and says why.</summary>
    Unavailable,

    Available,
}

/// <param name="InternalApiEnabled">Whether this host serves the Internal Agent API, the only way an Agents host reaches a turn.</param>
public sealed record AgentChatAvailability(bool InternalApiEnabled);

/// <summary>
/// Whether the New request page offers the chat (DOP-165, decision of 2026-12-07): the form stays the manual path whenever
/// the chat is off, unreachable, or not the person's. DOP-188 adds the spend stop here.
/// </summary>
public sealed class AgentChatOffers(AgentChat chat, AgentLimits limits, AgentChatAvailability availability)
{
    public ChatOffer Get()
    {
        try
        {
            if (!chat.MayChat())
            {
                return ChatOffer.NotOffered;
            }
        }
        catch (DomainException error) when (error.Code == AuthErrorCodes.Forbidden)
        {
            return ChatOffer.NotOffered;
        }

        return limits.Enabled && availability.InternalApiEnabled ? ChatOffer.Available : ChatOffer.Unavailable;
    }
}
