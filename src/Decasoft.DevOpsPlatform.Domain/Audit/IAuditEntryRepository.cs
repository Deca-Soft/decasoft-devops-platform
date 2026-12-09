using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>What a project or setting change's audit entry is about; <see cref="AuditEntry.SubjectId"/> is that row's id.</summary>
public enum AuditSubject
{
    Project = 1,
    Environment = 2,
    Member = 3,
    Setting = 4,
}

/// <summary>Insert only: the table is an append-only ledger.</summary>
public interface IAuditEntryRepository
{
    void Add(AuditEntry entry);

    Task<bool> ExistsAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<TResult?> GetByCreationKeyAsync<TResult>(Guid creationKey, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// A change request's newest entries, newest first; at most one more than <see cref="AuditEntry.RequestHistoryMaxCount"/>, so
    /// the caller knows when the list is cut. The caller checks first that the request is visible.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListLatestForChangeRequestAsync<TResult>(int changeRequestId, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The change request entries among <paramref name="auditEntryIds"/>, at most <see cref="AuditEntry.RequestHistoryMaxCount"/>.
    /// The caller checks first that their requests are visible.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListRequestEntriesAmongAsync<TResult>(IReadOnlyCollection<int> auditEntryIds, Expression<Func<AuditEntry, TResult>> selector, CancellationToken cancellationToken);
}
