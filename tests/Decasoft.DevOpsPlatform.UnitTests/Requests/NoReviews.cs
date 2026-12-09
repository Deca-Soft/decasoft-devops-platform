using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.UnitTests.Requests;

/// <summary>The review store of a test whose requests are made in the form: the submit check never reads it.</summary>
internal sealed class NoReviews : IReviewRepository
{
    public void AddChain(ReviewChain chain) => throw Unused();

    public void AddStepStart(ReviewStepStart start) => throw Unused();

    public void AddOutcome(ReviewStepOutcomeRecord outcome) => throw Unused();

    public void AddFinding(ReviewFinding finding) => throw Unused();

    public void AddAnswer(ReviewFindingAnswer answer) => throw Unused();

    public void AddInformationalAck(ReviewInformationalAck acknowledgement) => throw Unused();

    public Task<IReadOnlyList<RecordedAnswer>> ListAnswersAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken) => throw Unused();

    public Task<bool> IsAcknowledgedAsync(int chainId, CancellationToken cancellationToken) => throw Unused();

    public Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken) => throw Unused();

    public Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyList<ChainState>> ListChainsAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyList<IReadOnlyList<StepEnd>>> ListRequesterOutcomesOfConversationAsync(int conversationId, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyList<StepEnd>> ListOutcomesAsync(int chainId, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyList<ChainFinding>> ListFindingsAsync(int chainId, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyDictionary<int, string>> ListEvidenceAsync(int chainId, CancellationToken cancellationToken) => throw Unused();

    public Task<bool> TryCountChainStartAsync(int userId, DateOnly day, int max, CancellationToken cancellationToken) => throw Unused();

    public Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken) => throw Unused();

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) => throw Unused();

    public Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) => throw Unused();

    private static AssertFailedException Unused() => new("A form request's submit never reads the submit check.");
}
