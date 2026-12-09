using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;

namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>A chain with its outcomes so far: whether it is finished, completed or may run again (docs/23 §4.4).</summary>
public sealed record ChainState(int Id, Guid CreationKey, int RequestVersion, int Run, int StartedByUserId, IReadOnlyList<StepEnd> Outcomes);

/// <summary>The submit check's insert-only records (docs/23 §4.4 "Storage"); writes are saved by the unit of work.</summary>
public interface IReviewRepository
{
    /// <summary>The most chains one request version and side keeps: re-runs happen only after a chain in which no reviewer ran.</summary>
    public const int MaxChainsPerRequest = 200;

    void AddChain(ReviewChain chain);

    void AddStepStart(ReviewStepStart start);

    void AddOutcome(ReviewStepOutcomeRecord outcome);

    void AddFinding(ReviewFinding finding);

    void AddAnswer(ReviewFindingAnswer answer);

    void AddInformationalAck(ReviewInformationalAck acknowledgement);

    /// <returns>The answers to the request's findings on the side, any chain, newest first, at most <see cref="MaxAnswersPerRequest"/>.</returns>
    Task<IReadOnlyList<RecordedAnswer>> ListAnswersAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken);

    Task<bool> IsAcknowledgedAsync(int chainId, CancellationToken cancellationToken);

    /// <summary>Enough for every must-answer finding of the chains a request keeps in practice; older answers only stop carrying.</summary>
    public const int MaxAnswersPerRequest = 2_048;

    Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken);

    Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    /// <returns>The request's chains of the side, oldest first, each with its outcomes, at most <see cref="MaxChainsPerRequest"/>.</returns>
    Task<IReadOnlyList<ChainState>> ListChainsAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken);

    /// <returns>
    /// The outcomes of the requester-side chains whose review turns ran in the conversation, oldest first, at most
    /// <see cref="MaxChainsPerRequest"/>.
    /// </returns>
    Task<IReadOnlyList<IReadOnlyList<StepEnd>>> ListRequesterOutcomesOfConversationAsync(int conversationId, CancellationToken cancellationToken);

    /// <returns>The chain's outcomes, one per step at most, in step order.</returns>
    Task<IReadOnlyList<StepEnd>> ListOutcomesAsync(int chainId, CancellationToken cancellationToken);

    /// <returns>The chain's findings and disputes, in step and id order.</returns>
    Task<IReadOnlyList<ChainFinding>> ListFindingsAsync(int chainId, CancellationToken cancellationToken);

    /// <returns>The evidence refs of the chain's findings by id, for reviewer 3's input.</returns>
    Task<IReadOnlyDictionary<int, string>> ListEvidenceAsync(int chainId, CancellationToken cancellationToken);

    /// <returns>For a review turn, the requester of the request its chain checks: the budget request names that user for attribution only, never a User counter (docs/23 §10). Null for a chat turn.</returns>
    Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken);

    /// <summary>As <see cref="IAgentTurnRepository.InterruptExpiredAsync"/>, for review turns only: the review sweep's statement.</summary>
    Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken);

    /// <summary>Whether <see cref="InterruptExpiredReviewsAsync"/> would end a turn now; a read only.</summary>
    Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// The daily cap (docs/23 §4.4 "Limits"): creates the user's row for the day by its natural key when missing, then raises it
    /// with one conditional UPDATE while it is under <paramref name="max"/>. Runs only inside the chain start's transaction.
    /// </summary>
    /// <returns>Whether the start was counted; false past the cap.</returns>
    Task<bool> TryCountChainStartAsync(int userId, DateOnly day, int max, CancellationToken cancellationToken);
}
