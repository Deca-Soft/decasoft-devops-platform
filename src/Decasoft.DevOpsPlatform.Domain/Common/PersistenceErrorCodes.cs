namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>Stable codes the persistence layer uses when it translates database errors into <see cref="DomainException"/>.</summary>
public static class PersistenceErrorCodes
{
    /// <summary>
    /// A unique index rejected the row. For idempotency keys this means "already done", including the case
    /// of a retry after a lost commit (docs/17, "Inserts and retries").
    /// </summary>
    public const string DuplicateKey = "persistence.duplicate_key";

    /// <summary>
    /// The row changed or was deleted after it was loaded (its <c>Version</c> no longer matches). Nothing was saved and the
    /// unit of work tracks nothing afterwards: load again before retrying.
    /// </summary>
    public const string ConcurrencyConflict = "persistence.concurrency_conflict";
}
