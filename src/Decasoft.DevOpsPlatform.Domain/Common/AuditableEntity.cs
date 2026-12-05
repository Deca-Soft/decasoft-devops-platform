namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>
/// Base of every entity: int IDENTITY key, creation and modification stamps, and the
/// app-managed concurrency token (docs/17, "Base of every entity and auditing").
/// The stamps are filled by the persistence layer from the current user and TimeProvider;
/// entity methods call <see cref="Touch"/> so every change raises <see cref="Version"/>.
/// </summary>
public abstract class AuditableEntity
{
    public int Id { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public int CreatedByUserId { get; private set; }

    public DateTimeOffset? ModifiedAtUtc { get; private set; }

    public int? ModifiedByUserId { get; private set; }

    /// <summary>Incremented by every state change, including changes that only add child rows.</summary>
    public int Version { get; private set; }

    /// <summary>Marks the aggregate as changed so the root UPDATE always carries the concurrency token.</summary>
    protected void Touch() => Version++;

    internal void StampCreated(int userId, DateTimeOffset utcNow)
    {
        CreatedByUserId = userId;
        CreatedAtUtc = utcNow;
    }

    internal void StampModified(int userId, DateTimeOffset utcNow)
    {
        ModifiedByUserId = userId;
        ModifiedAtUtc = utcNow;
    }
}
