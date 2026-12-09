using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>A Running turn and its lease, with what its ticket names: the conversation's owner, or for a review step the user who started its chain, and what the Send acted with.</summary>
public sealed record LeasedTurn(
    int TurnId,
    int ConversationId,
    int UserId,
    Guid ObjectId,
    UserRoles SenderRoles,
    DateTimeOffset? SenderSessionIssuedAtUtc,
    Guid LeaseOwner,
    DateTimeOffset LeaseExpiresAtUtc,
    DateTimeOffset DeadlineUtc,
    byte Attempt,
    int? ChainId = null,
    string? ReviewerRole = null);

/// <summary>A review turn as it ended: its step's outcome and the next step's turn are written from it (docs/23 §4.4).</summary>
public sealed record EndedReviewTurn(
    int ChainId, int Step, string? PromptVersion, AgentTurnStatus Status, string? ErrorCode, UserRoles SenderRoles, DateTimeOffset? SenderSessionIssuedAtUtc);

/// <param name="Review">Null for a chat turn.</param>
public sealed record EndedTurn(int TurnId, int ConversationId, EndedReviewTurn? Review = null);

/// <summary>A reviewer prompt version the Agents host offers at a claim, per role (docs/23 §4.4 "Claim filter").</summary>
public sealed record ReviewerOffer(string ReviewerRole, string PromptVersion);

/// <summary>
/// The turn as a job row (docs/23 §6): every write but a lifecycle save is one conditional UPDATE that also raises
/// <see cref="AgentTurn.Version"/>. The claim's statements run only inside the claim's transaction.
/// </summary>
public interface IAgentTurnRepository
{
    /// <returns>The Running turn whose lease <paramref name="claimKey"/> holds and is still valid at <paramref name="nowUtc"/>.</returns>
    Task<LeasedTurn?> FindLeasedAsync(Guid claimKey, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <returns>For a review turn, the requester of the request its chain checks: every review step is charged to that User counter (docs/23 §15 item 8). Null for a chat turn.</returns>
    Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken);

    Task<bool> PromptVersionExistsAsync(string promptVersion, CancellationToken cancellationToken);

    void AddPromptVersion(AgentPromptVersion promptVersion);

    /// <summary>Moves the version's <see cref="AgentPromptVersion.LastClaimUtc"/> forward to <paramref name="nowUtc"/>, never back.</summary>
    Task MarkPromptVersionClaimedAsync(string promptVersion, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Makes ReadOnly, lowest id first, at most <paramref name="maxCount"/> open conversations whose prompt version of
    /// <paramref name="role"/> last claimed before <paramref name="idleSinceUtc"/>, or never, while another version claimed since.
    /// </summary>
    /// <returns>The conversations it made ReadOnly.</returns>
    Task<IReadOnlyList<int>> RetireConversationsAsync(string role, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// Fails with <see cref="AgentErrors.PromptVersionRetired"/> at most <paramref name="maxCount"/> review turns no worker runs
    /// (Queued, or Running with an expired lease) whose stamped version of their role last claimed before
    /// <paramref name="idleSinceUtc"/> while another version of that role claimed since (docs/23 §4.4 "Claim filter").
    /// </summary>
    Task<IReadOnlyList<EndedTurn>> FailReviewsOfRetiredAsync(DateTimeOffset nowUtc, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>As <see cref="InterruptExpiredAsync"/>, for review turns only: the review sweep's statement.</summary>
    Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>Whether <see cref="InterruptExpiredReviewsAsync"/> would end a turn now; a read only.</summary>
    Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the lowest claimable review turn whose role <paramref name="offers"/> names and whose prompt version is null or the
    /// offered one for that role, as <see cref="TryTakeAsync"/> takes a chat turn, stamping the offered version.
    /// </summary>
    Task<bool> TryTakeReviewAsync(Guid claimKey, IReadOnlyList<ReviewerOffer> offers, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken);

    /// <summary>Fails with <see cref="AgentErrors.PromptVersionRetired"/> at most <paramref name="maxCount"/> Queued chat turns of ReadOnly conversations.</summary>
    /// <returns>The turns it ended.</returns>
    Task<IReadOnlyList<EndedTurn>> FailQueuedOfRetiredAsync(int maxCount, CancellationToken cancellationToken);

    /// <summary>Ends as Cancelled at most <paramref name="maxCount"/> turns asked to stop that no worker runs: Queued, or Running with an expired lease.</summary>
    /// <returns>The turns it ended.</returns>
    Task<IReadOnlyList<EndedTurn>> CancelStoppedAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// Ends as Interrupted, never TimedOut, at most <paramref name="maxCount"/> turns past their deadline that no worker runs:
    /// Queued, or Running with an expired lease (CLAUDE.md invariant 17).
    /// </summary>
    /// <returns>The turns it ended.</returns>
    Task<IReadOnlyList<EndedTurn>> InterruptExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>Fails with <see cref="AgentErrors.TurnAbandoned"/> at most <paramref name="maxCount"/> Running turns whose lease expired before their deadline after <see cref="AgentTurn.MaxAttempts"/> claims.</summary>
    /// <returns>The turns it ended.</returns>
    Task<IReadOnlyList<EndedTurn>> AbandonExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the lowest Queued Chat turn, or Running one whose lease expired, before its deadline and under its attempt cap, of
    /// an open conversation whose prompt version is null or <paramref name="promptVersion"/>: one conditional UPDATE that sets
    /// the lease, raises Attempt and Version, then stamps the conversation's prompt version when it was null.
    /// </summary>
    /// <returns>Whether a turn was taken; <see cref="FindLeasedAsync"/> reads it.</returns>
    Task<bool> TryTakeAsync(Guid claimKey, string promptVersion, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken);

    /// <summary>The conversation's newest <paramref name="maxCount"/> in-context messages, at most, in sequence order.</summary>
    Task<IReadOnlyList<TResult>> ListNewestContextAsync<TResult>(
        int conversationId, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Heartbeat: extends a Running turn's lease that <paramref name="leaseOwner"/> holds and is still valid.</summary>
    /// <returns>Whether the lease was renewed.</returns>
    Task<bool> RenewLeaseAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken);

    /// <summary>
    /// A reserve's renewal (docs/23 §6.2 step 3): one conditional UPDATE that extends a Running turn's still valid lease that
    /// <paramref name="leaseOwner"/> holds, before its deadline, and counts the model call <paramref name="sequence"/> once, up to
    /// <paramref name="maxModelCalls"/>; a repeat of a counted sequence counts nothing more.
    /// </summary>
    /// <returns>Whether the row changed; false changes nothing.</returns>
    Task<bool> RenewForModelCallAsync(
        int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, int sequence, int maxModelCalls, CancellationToken cancellationToken);

    /// <summary>
    /// Step 10's fence (docs/23 §4.1): raises the Version of a Running turn whose still valid lease <paramref name="leaseOwner"/>
    /// holds, taking its row for the rest of the transaction.
    /// </summary>
    /// <returns>False when the turn ended, another worker holds it or the lease expired; nothing changed.</returns>
    Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>As <see cref="FenceAsync"/>, and counts one tool call of the message while fewer than <paramref name="maxToolCalls"/> were.</summary>
    Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken);

    Task<TResult?> FindModelCallAsync<TResult>(int turnId, int sequence, byte attempt, Expression<Func<AgentModelCall, TResult>> selector, CancellationToken cancellationToken);

    void AddModelCall(AgentModelCall modelCall);

    /// <summary>The conversation's in-context messages after <paramref name="afterSequence"/>, in sequence order, at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListContextAfterAsync<TResult>(
        int conversationId, int afterSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken);

    /// <returns>The conversation's highest message sequence; 0 with none.</returns>
    Task<int> LastSequenceAsync(int conversationId, CancellationToken cancellationToken);

    Task<TResult?> FindMessageAsync<TResult>(Guid creationKey, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken);

    Task<TResult?> GetAsync<TResult>(int turnId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken);

    Task<AgentTurn?> GetForUpdateAsync(int turnId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether a tool result of this turn holds a property named <c>untrusted</c> (docs/23 §4.3), found by text in its JSON.
    /// Results of the conversation's earlier turns are not looked at.
    /// </summary>
    Task<bool> HasUntrustedToolResultAsync(int turnId, CancellationToken cancellationToken);
}
