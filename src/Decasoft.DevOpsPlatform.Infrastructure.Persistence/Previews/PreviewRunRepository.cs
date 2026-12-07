using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Previews;

internal sealed class PreviewRunRepository(PlatformDbContext db) : IPreviewRunRepository
{
    public void Add(PreviewRun run) => db.Set<PreviewRun>().Add(run);

    public Task<PreviewRun?> GetForUpdateAsync(int previewRunId, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>().AsTracking().FirstOrDefaultAsync(r => r.Id == previewRunId, cancellationToken);

    public Task<PreviewRun?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>().AsTracking().FirstOrDefaultAsync(r => r.CreationKey == creationKey, cancellationToken);

    public Task<PreviewRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>().AsTracking().FirstOrDefaultAsync(r => r.ClaimKey == claimKey, cancellationToken);

    public Task<PreviewRun?> GetNextQueuedForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>()
            .AsTracking()
            .Where(r => r.Status == PreviewRunStatus.Queued && r.ExpiresAtUtc > nowUtc)
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<PreviewRun>()
            .Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber)
            .OrderByDescending(r => r.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
