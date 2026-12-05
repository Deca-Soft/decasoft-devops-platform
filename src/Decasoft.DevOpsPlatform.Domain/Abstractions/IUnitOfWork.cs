namespace Decasoft.DevOpsPlatform.Domain.Abstractions;

/// <summary>
/// Saves every change of one use case in a single transaction. Repositories never save;
/// the application service owns the unit of work (docs/17).
/// </summary>
public interface IUnitOfWork
{
    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// After a transient failure the whole operation runs again from an empty change tracker: it must load what it
    /// changes inside the operation and be safe to repeat.
    /// </summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken);
}
