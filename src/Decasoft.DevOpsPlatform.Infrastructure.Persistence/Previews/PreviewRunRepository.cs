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

    public Task<PreviewRun?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedRunIds, CancellationToken cancellationToken)
    {
        var minimumExpiry = nowUtc + PreviewRun.MinimumTimeToStart;
        return db.Set<PreviewRun>()
            .AsTracking()
            .Where(r => (r.Status == PreviewRunStatus.Queued || (r.Status == PreviewRunStatus.Running && !skippedRunIds.Contains(r.Id))) && r.ExpiresAtUtc >= minimumExpiry)
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        db.Set<PreviewRun>()
            .Where(r => r.Status == PreviewRunStatus.Queued || r.Status == PreviewRunStatus.Running)
            .MinAsync(r => (DateTimeOffset?)r.ExpiresAtUtc, cancellationToken);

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

    public async Task<IReadOnlyList<TResult>> ListLatestForVersionsAsync<TResult>(
        IReadOnlyDictionary<int, int> versionNumberByRequestId, Expression<Func<PreviewRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(versionNumberByRequestId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(versionNumberByRequestId.Count, ChangeRequest.ListMaxCount);
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        if (versionNumberByRequestId.Count == 0)
        {
            return [];
        }

        var runs = db.Set<PreviewRun>();
        return await runs
            .AsNoTracking()
            .Where(OfAnyVersion(versionNumberByRequestId))
            .Where(r => !runs.Any(newer => newer.ChangeRequestId == r.ChangeRequestId && newer.VersionNumber == r.VersionNumber && newer.Id > r.Id))
            .OrderBy(r => r.ChangeRequestId)
            .ThenBy(r => r.Id)
            .Take(ChangeRequest.ListMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    // EF translates no Contains over pairs. Each value is read from a closure, so SQL gets parameters, not literals, and one
    // seek per pair on IX_PreviewRuns_ChangeRequestId_VersionNumber_Id.
    private static Expression<Func<PreviewRun, bool>> OfAnyVersion(IReadOnlyDictionary<int, int> versionNumberByRequestId)
    {
        var run = Expression.Parameter(typeof(PreviewRun), "r");
        var pairs = versionNumberByRequestId.Select(pair =>
        {
            Expression<Func<int>> changeRequestId = () => pair.Key;
            Expression<Func<int>> versionNumber = () => pair.Value;
            return Expression.AndAlso(
                Expression.Equal(Expression.Property(run, nameof(PreviewRun.ChangeRequestId)), changeRequestId.Body),
                Expression.Equal(Expression.Property(run, nameof(PreviewRun.VersionNumber)), versionNumber.Body));
        });
        return Expression.Lambda<Func<PreviewRun, bool>>(pairs.Aggregate((any, next) => Expression.OrElse(any, next)), run);
    }
}
