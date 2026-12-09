using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Verifications;

public interface IRunVerificationRepository
{
    void Add(RunVerification verification);

    /// <summary>The verification alone: its changes and stack resources are not loaded.</summary>
    Task<RunVerification?> GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken);

    Task<RunVerification?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken);

    /// <summary>The request's verification whose row says queued or running, expired or not; the database holds at most one.</summary>
    Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken);

    /// <summary>
    /// The oldest verification still queued, or running and not in <paramref name="skippedIds"/>, with at least
    /// <see cref="Common.ExpiringRun{TStatus}.MinimumTimeToStart"/> left before its expiry at <paramref name="nowUtc"/>.
    /// </summary>
    Task<RunVerification?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken);

    /// <summary>The earliest expiry of the verifications whose row still says queued or running, expired or not; null when there is none.</summary>
    Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken);

    /// <summary>Up to <see cref="RunVerification.ExpiredBatchSize"/> verifications whose row still says queued or running at or after their expiry, oldest first.</summary>
    Task<IReadOnlyList<RunVerification>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>The request's newest verification, of any run.</summary>
    Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The newest verification of each run of the request, the latest run first (by version, then attempt); at most
    /// <see cref="Requests.ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken);
}
