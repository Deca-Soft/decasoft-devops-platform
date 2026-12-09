using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Previews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Verifications;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

internal sealed class EfUnitOfWork(PlatformDbContext context) : IUnitOfWork
{
    // SQL Server errors for a duplicate key: 2601 (unique index), 2627 (unique constraint or primary key).
    private const int DuplicateKeyInUniqueIndex = 2601;
    private const int DuplicateKeyInConstraint = 2627;

    // A CHECK or FOREIGN KEY constraint refused the statement.
    private const int ConstraintViolation = 547;

    public Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);

        // EnableRetryOnFailure needs the transaction inside the execution strategy (learn.microsoft.com/ef/core/miscellaneous/connection-resiliency#execution-strategies-and-transactions);
        // ExecuteDelete/ExecuteUpdate join the open transaction (learn.microsoft.com/ef/core/saving/execute-insert-update-delete#transactions).
        var strategy = context.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            (operation, context),
            async (_, state, ct) =>
            {
                state.context.ChangeTracker.Clear();
                var transaction = await state.context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await state.operation(ct).ConfigureAwait(false);
                    await SaveAsync(ct).ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return true;
                }
            },
            // Not needed: after a commit whose answer was lost, the re-run operation finds its own key or finished state and returns.
            verifySucceeded: null,
            cancellationToken);
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The stale entities keep their old Version and would conflict on every later save: drop them.
            context.ChangeTracker.Clear();
            throw new DomainException(PersistenceErrorCodes.ConcurrencyConflict, DomainErrorKind.Conflict, "The row was changed or deleted after it was loaded.");
        }
        catch (DbUpdateException error) when (IsDuplicateIn(error, PreviewRunConfiguration.OpenPerVersionIndex))
        {
            context.ChangeTracker.Clear();
            throw new DomainException(PreviewErrorCodes.OpenRunExists, DomainErrorKind.Conflict, "The version already has a preview waiting or running.");
        }
        catch (DbUpdateException error) when (IsDuplicateIn(error, RunVerificationConfiguration.OpenPerRequestIndex))
        {
            context.ChangeTracker.Clear();
            throw new DomainException(VerificationErrorCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a verification waiting or running.");
        }
        catch (DbUpdateException error) when (IsDuplicateIn(error, Requests.PlatformRunConfiguration.OpenPerRequestIndex))
        {
            context.ChangeTracker.Clear();
            throw new DomainException(PlatformRunCodes.OpenExists, DomainErrorKind.Conflict, "The request already has a platform run queued or deploying.");
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: DuplicateKeyInUniqueIndex or DuplicateKeyInConstraint })
        {
            // The rejected rows stay tracked and would be sent again on the next save: drop them.
            context.ChangeTracker.Clear();
            throw new DomainException(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");
        }
        catch (DbUpdateException error) when (IsEnvironmentRemovalRefusedByAChangeRequest(error))
        {
            // A request created after the removal checked for one.
            context.ChangeTracker.Clear();
            throw ProjectEnvironment.RemovalRefusedForChangeRequests();
        }
        catch (DbUpdateException error) when (IsChangeRequestForAMissingEnvironment(error))
        {
            // The environment was removed after the request's command read it, or is an environment of another project.
            context.ChangeTracker.Clear();
            throw ChangeRequest.EnvironmentNotFoundError();
        }
    }

    private static bool IsDuplicateIn(DbUpdateException error, string indexName) =>
        error.InnerException is SqlException { Number: DuplicateKeyInUniqueIndex or DuplicateKeyInConstraint } duplicate
        && duplicate.Message.Contains($"'{indexName}'", StringComparison.Ordinal);

    private static bool IsEnvironmentRemovalRefusedByAChangeRequest(DbUpdateException error) =>
        IsRefusedByTheRequestsEnvironmentKey(error)
        && error.Entries.Any(entry => entry is { State: EntityState.Deleted, Entity: ProjectEnvironment });

    private static bool IsChangeRequestForAMissingEnvironment(DbUpdateException error) =>
        IsRefusedByTheRequestsEnvironmentKey(error)
        && error.Entries.Any(entry => entry is { State: EntityState.Added, Entity: ChangeRequest });

    private static bool IsRefusedByTheRequestsEnvironmentKey(DbUpdateException error) =>
        error.InnerException is SqlException { Number: ConstraintViolation } refusal
        && refusal.Message.Contains(ChangeRequestConfiguration.EnvironmentForeignKey, StringComparison.Ordinal);
}
