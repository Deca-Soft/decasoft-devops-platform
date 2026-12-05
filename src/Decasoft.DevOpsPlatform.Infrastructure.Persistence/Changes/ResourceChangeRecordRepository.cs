using Decasoft.DevOpsPlatform.Domain.Changes;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Changes;

internal sealed class ResourceChangeRecordRepository(PlatformDbContext db) : IResourceChangeRecordRepository
{
    public Task<bool> ExistsAsync(string eventSource, string eventId, CancellationToken cancellationToken) =>
        db.Set<ResourceChangeRecord>().AnyAsync(r => r.EventSource == eventSource && r.EventId == eventId, cancellationToken);

    public void Add(ResourceChangeRecord record) => db.Set<ResourceChangeRecord>().Add(record);
}
