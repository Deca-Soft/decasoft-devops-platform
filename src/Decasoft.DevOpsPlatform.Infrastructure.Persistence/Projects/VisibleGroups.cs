using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Projects;

/// <summary>
/// Applies an <see cref="InventoryScope"/> in SQL, as an EXISTS against Environments (and ProjectMembers for a member). Groups
/// match on <c>ResourceGroupKey</c> under a binary collation, the rule of <see cref="ResourceGroupNames"/> (docs/17 "Grids and large reads").
/// </summary>
internal static class VisibleGroups
{
    public static IQueryable<InventoryItem> Visible(this IQueryable<InventoryItem> items, PlatformDbContext db, InventoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var environments = db.Set<ProjectEnvironment>();
        var members = db.Set<ProjectMember>();
        return scope switch
        {
            { Kind: InventoryScopeKind.All } => items,
            { Kind: InventoryScopeKind.Mapped } => items.Where(i => environments.Any(e => e.SubscriptionId == i.SubscriptionId && e.ResourceGroupKey == i.ResourceGroupKey)),
            { Kind: InventoryScopeKind.Member, MemberObjectId: { } objectId } => items.Where(i => environments.Any(e =>
                e.SubscriptionId == i.SubscriptionId && e.ResourceGroupKey == i.ResourceGroupKey
                && members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == objectId))),
            _ => items.Where(_ => false),
        };
    }

    public static IQueryable<InventoryScan> Visible(this IQueryable<InventoryScan> scans, PlatformDbContext db, InventoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var environments = db.Set<ProjectEnvironment>();
        var members = db.Set<ProjectMember>();
        return scope switch
        {
            { Kind: InventoryScopeKind.All } => scans,
            { Kind: InventoryScopeKind.Mapped } => scans.Where(s => environments.Any(e => e.SubscriptionId == s.SubscriptionId && e.ResourceGroupKey == s.ResourceGroupKey)),
            { Kind: InventoryScopeKind.Member, MemberObjectId: { } objectId } => scans.Where(s => environments.Any(e =>
                e.SubscriptionId == s.SubscriptionId && e.ResourceGroupKey == s.ResourceGroupKey
                && members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == objectId))),
            _ => scans.Where(_ => false),
        };
    }

    public static IQueryable<ProjectEnvironment> Visible(this IQueryable<ProjectEnvironment> environments, PlatformDbContext db, InventoryScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var members = db.Set<ProjectMember>();
        return scope switch
        {
            { Kind: InventoryScopeKind.All or InventoryScopeKind.Mapped } => environments,
            { Kind: InventoryScopeKind.Member, MemberObjectId: { } objectId } =>
                environments.Where(e => members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == objectId)),
            _ => environments.Where(_ => false),
        };
    }
}
