namespace Decasoft.DevOpsPlatform.Domain.Abstractions;

/// <summary>
/// Saves every change of one use case in a single transaction. Repositories never save;
/// the application service owns the unit of work (docs/17).
/// </summary>
public interface IUnitOfWork
{
    Task SaveAsync(CancellationToken cancellationToken);
}
