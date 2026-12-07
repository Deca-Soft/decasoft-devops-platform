using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>What a project change's audit entry is about; <see cref="AuditEntry.SubjectId"/> is that row's id.</summary>
public enum AuditSubject
{
    Project = 1,
    Environment = 2,
    Member = 3,
}

/// <summary>Insert only: the table is an append-only ledger.</summary>
public interface IAuditEntryRepository
{
    void Add(AuditEntry entry);

    Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken);
}
