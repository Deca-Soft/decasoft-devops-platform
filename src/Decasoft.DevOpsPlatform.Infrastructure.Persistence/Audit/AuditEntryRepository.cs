using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

internal sealed class AuditEntryRepository(PlatformDbContext db) : IAuditEntryRepository
{
    public void Add(AuditEntry entry) => db.Set<AuditEntry>().Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<AuditEntry>().AnyAsync(a => a.CreationKey == creationKey, cancellationToken);

    public Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<AuditEntry>().Where(a => a.CreationKey == creationKey).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(auditEntryIds);
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<AuditEntry>()
            .Where(a => auditEntryIds.Contains(a.Id) && a.ChangeRequestId != null)
            .OrderBy(a => a.Id)
            .Take(AuditEntry.RequestHistoryMaxCount)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<AuditEntry>()
            .Where(a => a.ChangeRequestId == changeRequestId)
            .OrderByDescending(a => a.Id)
            .Take(AuditEntry.RequestHistoryMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
