using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;

internal sealed class PlatformRunRepository(PlatformDbContext db) : IPlatformRunRepository
{
    public void Add(PlatformRun run) => db.Set<PlatformRun>().Add(run);

    public Task<PlatformRun?> GetForUpdateAsync(int platformRunId, CancellationToken cancellationToken) =>
        db.Set<PlatformRun>().AsTracking().FirstOrDefaultAsync(r => r.Id == platformRunId, cancellationToken);

    public Task<PlatformRun?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        db.Set<PlatformRun>().AsTracking().FirstOrDefaultAsync(r => r.ClaimKey == claimKey, cancellationToken);

    public Task<PlatformRun?> GetNextToTakeForUpdateAsync(IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken) =>
        db.Set<PlatformRun>()
            .AsTracking()
            .Where(r => r.Status == PlatformRunStatus.Queued || (r.Status == PlatformRunStatus.Running && !skippedIds.Contains(r.Id)))
            .OrderBy(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> AnyOpenForRequestAsync(int changeRequestId, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        db.Set<PlatformRun>().AnyAsync(
            r => r.ChangeRequestId == changeRequestId && (r.Status == PlatformRunStatus.Queued || r.Status == PlatformRunStatus.Running) && r.ExpiresAtUtc > nowUtc,
            cancellationToken);

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        db.Set<PlatformRun>()
            .Where(r => r.Status == PlatformRunStatus.Queued || r.Status == PlatformRunStatus.Running)
            .MinAsync(r => (DateTimeOffset?)r.ExpiresAtUtc, cancellationToken);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<PlatformRun, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<PlatformRun>()
            .Where(r => r.ChangeRequestId == changeRequestId)
            .OrderByDescending(r => r.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
