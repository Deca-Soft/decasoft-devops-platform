using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

internal sealed class EfUnitOfWork(PlatformDbContext context) : IUnitOfWork
{
    // SQL Server errors for a duplicate key: 2601 (unique index), 2627 (unique constraint or primary key).
    private const int DuplicateKeyInUniqueIndex = 2601;
    private const int DuplicateKeyInConstraint = 2627;

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicateKeyInUniqueIndex or DuplicateKeyInConstraint })
        {
            // The rejected rows stay tracked and would be sent again on the next save: drop them.
            context.ChangeTracker.Clear();
            throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
        }
    }
}
