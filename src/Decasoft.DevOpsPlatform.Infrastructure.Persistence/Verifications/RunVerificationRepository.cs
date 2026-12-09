using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Verifications;

internal sealed class RunVerificationRepository(PlatformDbContext db) : IRunVerificationRepository
{
    public void Add(RunVerification verification) => db.Set<RunVerification>().Add(verification);

    public Task<RunVerification?> GetForUpdateAsync(int runVerificationId, CancellationToken cancellationToken) =>
        db.Set<RunVerification>().AsTracking().FirstOrDefaultAsync(v => v.Id == runVerificationId, cancellationToken);

    public Task<RunVerification?> GetForUpdateByClaimKeyAsync(Guid claimKey, CancellationToken cancellationToken) =>
        db.Set<RunVerification>().AsTracking().FirstOrDefaultAsync(v => v.ClaimKey == claimKey, cancellationToken);

    public Task<RunVerification?> GetOpenForRequestForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) =>
        db.Set<RunVerification>()
            .AsTracking()
            .FirstOrDefaultAsync(
                v => v.ChangeRequestId == changeRequestId && (v.Status == VerificationStatus.Queued || v.Status == VerificationStatus.Running),
                cancellationToken);

    public Task<RunVerification?> GetNextToTakeForUpdateAsync(DateTimeOffset nowUtc, IReadOnlyCollection<int> skippedIds, CancellationToken cancellationToken)
    {
        var minimumExpiry = nowUtc + Domain.Common.ExpiringRun<VerificationStatus>.MinimumTimeToStart;
        return db.Set<RunVerification>()
            .AsTracking()
            .Where(v => (v.Status == VerificationStatus.Queued || (v.Status == VerificationStatus.Running && !skippedIds.Contains(v.Id))) && v.ExpiresAtUtc >= minimumExpiry)
            .OrderBy(v => v.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<DateTimeOffset?> GetEarliestOpenExpiryAsync(CancellationToken cancellationToken) =>
        db.Set<RunVerification>()
            .Where(v => v.Status == VerificationStatus.Queued || v.Status == VerificationStatus.Running)
            .MinAsync(v => (DateTimeOffset?)v.ExpiresAtUtc, cancellationToken);

    public async Task<IReadOnlyList<RunVerification>> ListExpiredOpenForUpdateAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
        await db.Set<RunVerification>()
            .AsTracking()
            .Where(v => (v.Status == VerificationStatus.Queued || v.Status == VerificationStatus.Running) && v.ExpiresAtUtc <= nowUtc)
            .OrderBy(v => v.Id)
            .Take(RunVerification.ExpiredBatchSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<TResult?> GetLatestForRequestAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<RunVerification>()
            .Where(v => v.ChangeRequestId == changeRequestId)
            .OrderByDescending(v => v.Id)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListLatestPerRunAsync<TResult>(int changeRequestId, Expression<Func<RunVerification, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var verifications = db.Set<RunVerification>();
        return await verifications
            .Where(v => v.ChangeRequestId == changeRequestId
                && !verifications.Any(newer => newer.ChangeRequestId == v.ChangeRequestId && newer.VersionNumber == v.VersionNumber && newer.Attempt == v.Attempt && newer.Id > v.Id))
            .OrderByDescending(v => v.VersionNumber)
            .ThenByDescending(v => v.Attempt)
            .Take(Domain.Requests.ChangeRequest.ListMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
