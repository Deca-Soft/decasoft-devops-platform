using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>Ordered from narrowest to widest: each kind sees everything the ones before it see.</summary>
public enum InventoryScopeKind
{
    None = 0,

    /// <summary>The groups of the environments of the projects the person is a member of.</summary>
    Member = 1,

    /// <summary>Every group that has an environment.</summary>
    Mapped = 2,

    /// <summary>Every group, mapped or not.</summary>
    All = 3,
}

/// <summary>
/// Which inventory rows a person may see. The Application layer resolves it from the signed-in user; repositories apply
/// it in SQL. It never comes from the UI.
/// </summary>
public sealed record InventoryScope
{
    private InventoryScope(InventoryScopeKind kind, Guid? memberObjectId)
    {
        Kind = kind;
        MemberObjectId = memberObjectId;
    }

    public static InventoryScope None { get; } = new(InventoryScopeKind.None, null);

    public static InventoryScope Mapped { get; } = new(InventoryScopeKind.Mapped, null);

    public static InventoryScope All { get; } = new(InventoryScopeKind.All, null);

    public InventoryScopeKind Kind { get; }

    /// <summary>The Entra object ID whose memberships count; set for <see cref="InventoryScopeKind.Member"/> only.</summary>
    public Guid? MemberObjectId { get; }

    public static InventoryScope Member(Guid memberObjectId) =>
        memberObjectId == Guid.Empty
            ? throw new DomainException("inventory.scope_member_required", DomainErrorKind.Validation, "A member scope needs the person's Entra object ID.")
            : new InventoryScope(InventoryScopeKind.Member, memberObjectId);

    /// <summary>A member's groups are all mapped, so the union of two scopes is the wider one.</summary>
    public InventoryScope Union(InventoryScope other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Kind == InventoryScopeKind.Member && other.Kind == InventoryScopeKind.Member && MemberObjectId != other.MemberObjectId)
        {
            throw new ArgumentException("Two people's member scopes can't be joined into one scope.", nameof(other));
        }

        return other.Kind > Kind ? other : this;
    }
}
