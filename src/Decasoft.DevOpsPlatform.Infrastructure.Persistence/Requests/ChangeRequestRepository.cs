using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;

internal sealed class ChangeRequestRepository(PlatformDbContext db) : IChangeRequestRepository
{
    public void Add(ChangeRequest request) => db.Set<ChangeRequest>().Add(request);

    public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AsTracking().FirstOrDefaultAsync(r => r.Id == changeRequestId, cancellationToken);

    public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AsTracking().Include(r => r.Versions).FirstOrDefaultAsync(r => r.Id == changeRequestId, cancellationToken);

    public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AsTracking().Include(r => r.Runs).FirstOrDefaultAsync(r => r.Id == changeRequestId, cancellationToken);

    public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AsTracking().FirstOrDefaultAsync(r => r.CreationKey == creationKey, cancellationToken);

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
        GetVisibleAsync(changeRequestId, RequestScope.All, selector, cancellationToken);

    public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);

        // In one query a request's versions and decisions multiply each other's rows. The split reads are not one snapshot;
        // a command made from a stale read fails on its expected version.
        return Visible(scope)
            .AsSplitQuery()
            .Where(r => r.Id == changeRequestId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AnyAsync(r => r.EnvironmentId == environmentId, cancellationToken);

    public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AnyAsync(r => r.EnvironmentId == environmentId && ChangeRequest.OpenStatuses.Contains(r.Status), cancellationToken);

    public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AnyAsync(
            r => r.EnvironmentId == environmentId && r.StackKey == stackKey && ChangeRequest.OpenStatuses.Contains(r.Status), cancellationToken);

    public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>()
            .Where(r => r.EnvironmentId == environmentId && r.StackKey == stackKey && r.Id != exceptChangeRequestId)
            .SelectMany(r => r.Runs)
            .AnyAsync(run => run.MarkedAtUtc > afterUtc, cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(
        IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changeRequestIds);
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await Visible(scope)
            .Where(r => changeRequestIds.Contains(r.Id))
            .OrderBy(r => r.Id)
            .Take(ChangeRequest.ListMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ChangeRequest>()
            .Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await Visible(scope)
            .Where(r => r.RequesterUserId == requesterUserId)
            .OrderByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await Visible(scope)
            .Where(r => r.Status == ChangeRequestStatus.Submitted
                && r.RequesterUserId != approverUserId
                && (r.FirstApproverUserId == null || r.FirstApproverUserId != approverUserId))
            .OrderBy(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var listed = Visible(scope).Where(r => r.Status == status);
        if (requesterUserId is { } requester)
        {
            listed = listed.Where(r => r.RequesterUserId == requester);
        }

        return await listed
            .OrderBy(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await Visible(scope)
            .Where(r => r.Status == status)
            .OrderByDescending(r => r.ModifiedAtUtc)
            .ThenByDescending(r => r.Id)
            .Take(ChangeRequest.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private IQueryable<ChangeRequest> Visible(RequestScope scope) => RequestVisibility.Of(db, scope);
}
