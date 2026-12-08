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

    /// <summary>The oldest run still queued and not expired at <paramref name="nowUtc"/>; its changes are not loaded.</summary>
    Task<PreviewRun?> GetNextQueuedForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <see cref="PreviewRun.ExpiredBatchSize"/> runs whose row still says queued or running at or after their expiry,
    /// oldest first; their changes are not loaded.
    /// </summary>
    Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>The runs <paramref name="requestedByUserId"/> queued that are still queued or running and not expired at <paramref name="nowUtc"/>.</summary>
    Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken);

    Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The newest run of each of <paramref name="changeRequestIds"/> that has one, whatever version it is for, by request id; at
    /// most <see cref="Requests.ChangeRequest.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestForRequestsAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken);
}
