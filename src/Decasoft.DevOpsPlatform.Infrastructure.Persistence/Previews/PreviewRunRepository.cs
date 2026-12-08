using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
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

    public Task<PreviewRun?> GetOpenForVersionForUpdateAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>()
            .AsTracking()
            .FirstOrDefaultAsync(
                r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber && (r.Status == PreviewRunStatus.Queued || r.Status == PreviewRunStatus.Running),
                cancellationToken);

    public Task<PreviewRun?> GetNextQueuedForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>()
            .AsTracking()
            .Where(r => r.Status == PreviewRunStatus.Queued && r.ExpiresAtUtc > nowUtc)
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PreviewRun>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        await db.Set<PreviewRun>()
            .AsTracking()
            .Where(r => (r.Status == PreviewRunStatus.Queued || r.Status == PreviewRunStatus.Running) && r.ExpiresAtUtc <= nowUtc)
            .OrderBy(r => r.Id)
            .Take(PreviewRun.ExpiredBatchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<int> CountOpenRequestedByAsync(int requestedByUserId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<PreviewRun>()
            .CountAsync(
                r => (r.Status == PreviewRunStatus.Queued || r.Status == PreviewRunStatus.Running) && r.RequestedByUserId == requestedByUserId && r.ExpiresAtUtc > nowUtc,
                cancellationToken);

    public Task<TResult?> GetLatestForVersionAsync<TResult>(int changeRequestId, int versionNumber, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<PreviewRun>()
            .Where(r => r.ChangeRequestId == changeRequestId && r.VersionNumber == versionNumber)
            .OrderByDescending(r => r.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListLatestForRequestsAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changeRequestIds);
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var runs = db.Set<PreviewRun>();
        return await runs
            .AsNoTracking()
            .Where(r => changeRequestIds.Contains(r.ChangeRequestId) && !runs.Any(newer => newer.ChangeRequestId == r.ChangeRequestId && newer.Id > r.Id))
            .OrderBy(r => r.ChangeRequestId)
            .ThenBy(r => r.Id)
            .Take(ChangeRequest.ListMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
