using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>The submit check's insert-only records (docs/23 §4.4 "Storage"); writes are saved by the unit of work.</summary>
public interface IReviewRepository
{
    void AddChain(ReviewChain chain);

    void AddStepStart(ReviewStepStart start);

    void AddOutcome(ReviewStepOutcomeRecord outcome);

    void AddFinding(ReviewFinding finding);

    Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken);

    Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    /// <returns>The chain's outcomes, one per step at most, in step order.</returns>
    Task<IReadOnlyList<StepEnd>> ListOutcomesAsync(int chainId, CancellationToken cancellationToken);

    /// <returns>The chain's findings and disputes, in step and id order.</returns>
    Task<IReadOnlyList<ChainFinding>> ListFindingsAsync(int chainId, CancellationToken cancellationToken);

    /// <returns>The evidence refs of the chain's findings by id, for reviewer 3's input.</returns>
    Task<IReadOnlyDictionary<int, string>> ListEvidenceAsync(int chainId, CancellationToken cancellationToken);
}
