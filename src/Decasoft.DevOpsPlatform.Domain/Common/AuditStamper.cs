namespace Decasoft.DevOpsPlatform.Domain.Common;

/// <summary>
/// The only way outside the domain to set audit stamps. Used by the persistence interceptor,
/// which references the Domain assembly only.
/// </summary>
public static class AuditStamper
{
    public static void MarkCreated(AuditableEntity entity, int userId, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.StampCreated(userId, utcNow);
    }

    public static void MarkModified(AuditableEntity entity, int userId, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.StampModified(userId, utcNow);
    }
}
