namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>Insert only: the table is an append-only ledger.</summary>
public interface IAuditEntryRepository
{
    void Add(AuditEntry entry);
}
