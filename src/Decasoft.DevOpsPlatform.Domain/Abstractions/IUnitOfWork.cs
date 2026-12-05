namespace Decasoft.DevOpsPlatform.Domain.Abstractions;

/// <summary>
/// Saves every change of one use case in a single transaction. Repositories never save;
/// the application service owns the unit of work (docs/17).
/// </summary>
public interface IUnitOfWork
{
    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="operation"/> and then saves, all in one database transaction, for work that mixes
    /// set-based statements (ExecuteDelete/ExecuteUpdate, which don't go through the save) with tracked changes.
    /// With connection retries on, the whole operation can run again after a transient failure, starting from an
    /// empty change tracker: it must load what it changes inside the operation and be safe to repeat.
    /// </summary>
    Task ExecuteInTransactionAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken);
}
