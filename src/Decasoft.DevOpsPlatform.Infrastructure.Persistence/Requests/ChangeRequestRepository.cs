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

    public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ChangeRequest>().AsTracking().FirstOrDefaultAsync(r => r.CreationKey == creationKey, cancellationToken);

    public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<ChangeRequest>()
            .Where(r => r.Id == changeRequestId)
            .Select(selector)
            .FirstOrDefaultAsync(cancellationToken);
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
}
