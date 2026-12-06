using Decasoft.DevOpsPlatform.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

internal sealed class AuditEntryRepository(PlatformDbContext db) : IAuditEntryRepository
{
    public void Add(AuditEntry entry) => db.Set<AuditEntry>().Add(entry);

    public Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<AuditEntry>().AnyAsync(a => a.CreationKey == creationKey, cancellationToken);
}
