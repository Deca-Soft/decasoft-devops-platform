namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>Stable codes the persistence layer uses when it translates database errors into <see cref="DomainException"/>.</summary>
public static class PersistenceErrorCodes
{
    /// <summary>
    /// A unique index rejected the row. For idempotency keys this means "already done", including the case
    /// of a retry after a lost commit (docs/17, "Inserts and retries").
    /// </summary>
    public const string DuplicateKey = "persistence.duplicate_key";
}
