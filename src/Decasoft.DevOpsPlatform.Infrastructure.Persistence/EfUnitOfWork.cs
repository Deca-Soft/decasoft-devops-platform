using Decasoft.DevOpsPlatform.Domain.Abstractions;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

internal sealed class EfUnitOfWork(PlatformDbContext context) : IUnitOfWork
{
    public Task SaveAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
