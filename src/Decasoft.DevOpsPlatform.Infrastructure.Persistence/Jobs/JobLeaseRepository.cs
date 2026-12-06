using Decasoft.DevOpsPlatform.Domain.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Jobs;

// Single UPDATE statements: SQL Server finds the row under an update lock and checks the WHERE again once it has it, also
// with read committed snapshot, so of two processes racing for an expired lease only one gets a row back
// (learn.microsoft.com/sql/relational-databases/sql-server-transaction-locking-and-row-versioning-guide).
internal sealed class JobLeaseRepository(PlatformDbContext db) : IJobLeaseRepository
{
    public void Add(JobLease lease) => db.Set<JobLease>().Add(lease);

    public Task<bool> ExistsAsync(string name, CancellationToken cancellationToken) =>
        db.Set<JobLease>().AnyAsync(l => l.Name == name, cancellationToken);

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
