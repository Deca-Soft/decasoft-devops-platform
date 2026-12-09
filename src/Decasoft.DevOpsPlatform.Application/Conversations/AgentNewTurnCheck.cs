using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// Whether a new turn may start, asked by Send and by claim (docs/23 §6.2): the kill switch, and the conversation's prompt
/// version not retired. The one place DOP-188 adds the spend stop. It also tells waiting claims that a turn was queued.
/// </summary>
public sealed class AgentNewTurnCheck(AgentLimits limits, IConversationRepository conversations, AgentTurnSignal signal, AgentConversationNotifier notifier, TimeProvider time)
{
    /// <summary>Longer than a deploy: a version idle this long while another version of its role claims is retired.</summary>
    public static readonly TimeSpan RetiredAfter = TimeSpan.FromMinutes(10);

    /// <param name="promptVersion">The conversation's, stamped at its first claim; null before it, or when no conversation is asked about.</param>
    /// <returns>The refusal's code; null when the turn may start.</returns>
    public async Task<string?> RefusalAsync(string? promptVersion, CancellationToken cancellationToken)
    {
        if (!limits.Enabled)
        {
            return AgentErrors.Disabled;
        }

        return promptVersion is not null
            && await conversations.IsPromptVersionRetiredAsync(promptVersion, time.GetUtcNow() - RetiredAfter, cancellationToken).ConfigureAwait(false)
                ? AgentErrors.PromptVersionRetired
                : null;
    }

    /// <exception cref="Domain.Common.DomainException"><see cref="AgentErrors.Disabled"/> or <see cref="AgentErrors.PromptVersionRetired"/>.</exception>
    public async Task DemandAsync(string? promptVersion, CancellationToken cancellationToken)
    {
        switch (await RefusalAsync(promptVersion, cancellationToken).ConfigureAwait(false))
        {
            case AgentErrors.Disabled:
                throw AgentErrors.DisabledError();
            case AgentErrors.PromptVersionRetired:
                throw AgentErrors.PromptVersionRetiredError();
        }
    }

    /// <summary>Called once a turn is committed as Queued.</summary>
    public void Queued() => signal.Pulse();

    /// <summary>Called once Stop is committed: the conversation's other open chats hear it, a Queued turn having ended.</summary>
    public void Stopped(int conversationId) => notifier.Publish(conversationId);
}
