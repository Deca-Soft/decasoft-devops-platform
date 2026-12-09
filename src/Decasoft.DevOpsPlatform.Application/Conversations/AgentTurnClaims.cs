using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// The user ticket's payload (docs/23 §3): for whom and for which turn the Agents host calls. It outlives the turn's deadline by a
/// lease, so a worker whose deadline fired can still finish the turn as TimedOut; the turn's state and lease decide the rest.
/// </summary>
/// <param name="SessionIssuedAtUtc">The session the person sent from; the ticket is refused once their sessions end after it.</param>
public sealed record AgentTicket(
    int UserId, Guid ObjectId, UserRoles Roles, int ConversationId, int TurnId, Guid LeaseOwner, DateTimeOffset? SessionIssuedAtUtc, DateTimeOffset ExpiresAtUtc)
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public static AgentTicket For(LeasedTurn turn, TimeSpan leaseDuration)
    {
        ArgumentNullException.ThrowIfNull(turn);
        return new(turn.OwnerUserId, turn.OwnerObjectId, turn.SenderRoles, turn.ConversationId, turn.TurnId, turn.LeaseOwner, turn.SenderSessionIssuedAtUtc, turn.DeadlineUtc + leaseDuration);
    }
}

/// <param name="ClaimKey">Kept by the Agents host until a reply arrives: a claim whose reply was lost is answered with the same lease.</param>
/// <param name="PromptVersion">The SHA-256 the Agents host computes over its prompt, tools and model settings (docs/23 §6.1).</param>
public sealed record ClaimRequest(Guid ClaimKey, string PromptVersion, int PromptBytes, string? FallbackModels);

/// <param name="Messages">
/// The conversation's newest in-context messages, the ones the turn answers, in order: at most <see cref="ConversationMessage.ReadMaxCount"/>.
/// When older ones exist, the first is a user message that holds no tool results.
/// </param>
/// <param name="OlderMessages">Whether in-context messages older than the first returned exist.</param>
public sealed record ClaimedTurn(LeasedTurn Turn, AgentTicket Ticket, IReadOnlyList<ConversationMessageDto> Messages, bool OlderMessages);

/// <summary>
/// The Agents host's claim (docs/23 §6.2 step 2): one transaction ends what no worker runs any more, registers the caller's
/// prompt version, retires conversations of a version no longer claiming, and takes one turn. Job-only: no page runs it.
/// </summary>
public sealed class AgentTurnClaims(
    IAgentTurnRepository turns, IUnitOfWork unitOfWork, AgentNewTurnCheck newTurn, AgentTurnSignal signal, Tools.AgentToolResults toolResults, AgentLimits limits, TimeProvider time)
{
    /// <summary>Turns, and conversations, one claim ends at most for each reason; the next claim goes on.</summary>
    public const int MaxEndedPerClaim = 20;

    public const string ChatRole = "Chat";

    /// <summary>Waits up to <see cref="AgentLimits.ClaimWait"/> for a turn; a Send of this process wakes the wait.</summary>
    /// <returns>Null when no turn was free, or the agent is off, until the wait ended.</returns>
    public Task<ClaimedTurn?> ClaimAsync(ClaimRequest request, CancellationToken cancellationToken) => ClaimAsync(request, Unheard, cancellationToken);

    /// <param name="changed">Called after each commit with each conversation whose turn the claim ended or which it retired.</param>
    public async Task<ClaimedTurn?> ClaimAsync(ClaimRequest request, Action<int> changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        Validate(request);
        var until = time.GetUtcNow() + limits.ClaimWait;
        while (true)
        {
            var queued = signal.Next;
            if (await ClaimOnceAsync(request, changed, cancellationToken).ConfigureAwait(false) is { } claimed)
            {
                return claimed;
            }

            var left = until - time.GetUtcNow();
            if (left <= TimeSpan.Zero)
            {
                return null;
            }

            using var waited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await Task.WhenAny(queued, Task.Delay(left, time, waited.Token)).ConfigureAwait(false);
            await waited.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <returns>Null when no turn is free or the agent is off.</returns>
    public Task<ClaimedTurn?> ClaimOnceAsync(ClaimRequest request, CancellationToken cancellationToken) => ClaimOnceAsync(request, Unheard, cancellationToken);

    /// <param name="changed">Called after the commit with each conversation whose turn the claim ended or which it retired.</param>
    public async Task<ClaimedTurn?> ClaimOnceAsync(ClaimRequest request, Action<int> changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        Validate(request);
        if (await newTurn.RefusalAsync(promptVersion: null, cancellationToken).ConfigureAwait(false) is not null)
        {
            return null;
        }

        LeasedTurn? leased = null;
        var ended = new HashSet<int>();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await unitOfWork.ExecuteInTransactionAsync(
                    async ct =>
                    {
                        leased = null;
                        ended.Clear();
                        leased = await ClaimInTransactionAsync(request, ended, ct).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey && attempt == 1)
            {
                // Another claim registered the same new prompt version first; it exists now.
            }
        }

        foreach (var conversationId in ended.Order())
        {
            changed(conversationId);
        }

        if (leased is null)
        {
            return null;
        }

        var messages = await turns.ListNewestContextAsync(leased.ConversationId, ConversationMessage.ReadMaxCount + 1, ConversationProjections.Message, cancellationToken)
            .ConfigureAwait(false);
        var older = messages.Count > ConversationMessage.ReadMaxCount;
        return new ClaimedTurn(leased, AgentTicket.For(leased, limits.LeaseDuration), older ? FromFirstUserMessage(messages.Skip(1)) : messages, older);
    }

    // A cut window may start inside a tool exchange, and the Messages API refuses a tool_result whose tool_use it lacks
    // (DOP-208): it starts at the first user message that holds no tool results.
    private static List<ConversationMessageDto> FromFirstUserMessage(IEnumerable<ConversationMessageDto> window) =>
        [.. window.SkipWhile(m => m.Role != MessageRole.User || m.Origin == MessageOrigin.ToolResults)];

    // Each step re-runs whole after a lost commit, and the first finds the turn the lost attempt took.
    private async Task<LeasedTurn?> ClaimInTransactionAsync(ClaimRequest request, HashSet<int> changed, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (await turns.FindLeasedAsync(request.ClaimKey, now, cancellationToken).ConfigureAwait(false) is { } held)
        {
            return held;
        }

        if (!await turns.PromptVersionExistsAsync(request.PromptVersion, cancellationToken).ConfigureAwait(false))
        {
            turns.AddPromptVersion(AgentPromptVersion.Register(request.PromptVersion, ChatRole, request.PromptBytes, request.FallbackModels));
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        await turns.MarkPromptVersionClaimedAsync(request.PromptVersion, now, cancellationToken).ConfigureAwait(false);
        changed.UnionWith(await turns.RetireConversationsAsync(ChatRole, now - AgentNewTurnCheck.RetiredAfter, MaxEndedPerClaim, cancellationToken).ConfigureAwait(false));
        changed.UnionWith((await turns.FailQueuedOfRetiredAsync(MaxEndedPerClaim, cancellationToken).ConfigureAwait(false)).Select(turn => turn.ConversationId));
        List<EndedTurn> ended =
        [
            .. await turns.CancelStoppedAsync(now, MaxEndedPerClaim, cancellationToken).ConfigureAwait(false),
            .. await turns.InterruptExpiredAsync(now, MaxEndedPerClaim, cancellationToken).ConfigureAwait(false),
            .. await turns.AbandonExpiredAsync(now, MaxEndedPerClaim, cancellationToken).ConfigureAwait(false),
        ];
        foreach (var turn in ended)
        {
            changed.Add(turn.ConversationId);
            await toolResults.ClosePendingAsync(turn.ConversationId, turn.TurnId, cancellationToken).ConfigureAwait(false);
        }

        return await turns.TryTakeAsync(request.ClaimKey, request.PromptVersion, now, now + limits.LeaseDuration, cancellationToken).ConfigureAwait(false)
            ? await turns.FindLeasedAsync(request.ClaimKey, now, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private static void Unheard(int conversationId)
    {
    }

    private static void Validate(ClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ClaimKey == Guid.Empty || !AgentPromptVersion.IsPromptVersion(request.PromptVersion) || request.PromptBytes < 1
            || request.FallbackModels?.Length > AgentPromptVersion.FallbackModelsMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A claim needs its key, a prompt version, its size and at most 512 characters of fallback models.");
        }
    }
}
