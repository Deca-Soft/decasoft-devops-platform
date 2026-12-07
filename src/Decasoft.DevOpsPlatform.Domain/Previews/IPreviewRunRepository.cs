using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Previews;

public interface IPreviewRunRepository
{
    void Add(PreviewRun run);

    /// <summary>The run alone: its changes are not loaded.</summary>
    Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken);

    Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken);

    /// <summary>The oldest run still queued and not expired at <paramref name="nowUtc"/>; its changes are not loaded.</summary>
    Task<PreviewRun?> GetNextQueuedForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken);

    /// <summary>The newest run of the version, or null when it has none.</summary>
    Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken);
}
