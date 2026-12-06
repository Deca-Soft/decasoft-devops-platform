using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>Which inventory the current user sees: the role table of docs/23 §5, the union over the user's roles.</summary>
public interface IVisibleScopeResolver
{
    /// <returns><see cref="InventoryScope.None"/> when no role gives a scope: nothing is visible.</returns>
    InventoryScope Resolve();
}

public static class VisibilityTable
{
    /// <summary>A role missing here sees nothing (deny by default).</summary>
    public static FrozenDictionary<string, InventoryScopeKind> Rows { get; } = new Dictionary<string, InventoryScopeKind>(StringComparer.Ordinal)
    {
        [AppRoles.Admin] = InventoryScopeKind.All,
        [AppRoles.Approver] = InventoryScopeKind.Mapped,
        [AppRoles.BackupApprover] = InventoryScopeKind.Mapped,
        [AppRoles.Requester] = InventoryScopeKind.Member,
        [AppRoles.Viewer] = InventoryScopeKind.Member,
    }.ToFrozenDictionary(StringComparer.Ordinal);
}

public sealed class VisibleScopeResolver(ICurrentUser user) : IVisibleScopeResolver
{
    public InventoryScope Resolve()
    {
        var scope = InventoryScope.None;
        foreach (var role in user.Roles)
        {
            scope = scope.Union(VisibilityTable.Rows.GetValueOrDefault(role) switch
            {
                InventoryScopeKind.All => InventoryScope.All,
                InventoryScopeKind.Mapped => InventoryScope.Mapped,
                InventoryScopeKind.Member => InventoryScope.Member(user.ObjectId),
                _ => InventoryScope.None,
            });
        }

        return scope;
    }
}
