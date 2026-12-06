using Decasoft.DevOpsPlatform.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Jobs;

// Single UPDATEs: SQL Server checks the WHERE again under the row's update lock, also with read committed snapshot, so of
// two processes racing for an expired lease only one gets a row back.
internal sealed class JobLeaseRepository(PlatformDbContext db) : IJobLeaseRepository
{
    public void Add(JobLease lease) => db.Set<JobLease>().Add(lease);

    public Task<DateTimeOffset?> GetExpiryAsync(string name, CancellationToken cancellationToken) =>
        db.Set<JobLease>().Where(l => l.Name == name).Select(l => (DateTimeOffset?)l.ExpiresAtUtc).FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> TryTakeAsync(string name, Guid ownerId, DateTimeOffset nowUtc, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken) =>
        await db.Set<JobLease>()
            .Where(l => l.Name == name && (l.ExpiresAtUtc <= nowUtc || l.OwnerId == ownerId))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(l => l.OwnerId, ownerId)
                    .SetProperty(l => l.ExpiresAtUtc, expiresAtUtc)
                    .SetProperty(l => l.Version, l => l.Version + 1),
                cancellationToken)
            .ConfigureAwait(false) == 1;

    public async Task<bool> TryExtendAsync(string name, Guid ownerId, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken) =>
        await db.Set<JobLease>()
            .Where(l => l.Name == name && l.OwnerId == ownerId)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(l => l.ExpiresAtUtc, expiresAtUtc)
                    .SetProperty(l => l.Version, l => l.Version + 1),
                cancellationToken)
            .ConfigureAwait(false) == 1;
}
