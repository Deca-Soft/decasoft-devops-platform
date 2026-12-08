using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Previews;

public interface IPreviewRunRepository
{
    void Add(PreviewRun run);

    /// <summary>The run alone: its changes are not loaded.</summary>
    Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken);

    Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken);

    /// <summary>
    /// The version's run whose row says queued or running, expired or not; the database holds at most one. Its changes are
    /// not loaded.
    /// </summary>
    Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken);

    /// <summary>
    /// The oldest run still queued, or running and not in <paramref name="skippedRunIds"/>, with at least
    /// <see cref="PreviewRun.MinimumTimeToStart"/> left before its expiry at <paramref name="nowUtc"/>; its changes are not loaded.
    /// </summary>
    Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken);

    /// <summary>The earliest expiry of the runs whose row still says queued or running, expired or not; null when there is none.</summary>
    Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Up to <see cref="PreviewRun.ExpiredBatchSize"/> runs whose row still says queued or running at or after their expiry,
    /// oldest first; their changes are not loaded.
    /// </summary>
    Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>The runs <paramref name="requestedByUserId"/> queued that are still queued or running and not expired at <paramref name="nowUtc"/>.</summary>
    Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The newest run of each request's version in <paramref name="versionNumberByRequestId"/> that has one, by request id; a
    /// newer run of another version of the request doesn't hide it.
    /// </summary>
    /// <param name="versionNumberByRequestId">At most <see cref="Requests.ChangeRequest.ListMaxCount"/> requests.</param>
    Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
        IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken);
}
