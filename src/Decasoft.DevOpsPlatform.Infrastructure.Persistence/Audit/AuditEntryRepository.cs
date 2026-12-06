using Decasoft.DevOpsPlatform.Domain.Audit;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Audit;

internal sealed class AuditEntryRepository(PlatformDbContext db) : IAuditEntryRepository
{
    public void Add(AuditEntry entry) => db.Set<AuditEntry>().Add(entry);
}
