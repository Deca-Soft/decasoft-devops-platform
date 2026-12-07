using System.Collections.Frozen;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Security;

/// <summary>What the current user sees: the role tables below, the union over the user's roles.</summary>
public interface IVisibleScopeResolver
{
    /// <summary>The inventory, by the role table of docs/23 §5.</summary>
    /// <returns><see cref="InventoryScope.None"/> when no role gives a scope: nothing is visible.</returns>
    InventoryScope Resolve();

    /// <summary>The change requests a read sees, from the token's roles; a request outside it reads as not found.</summary>
    /// <returns><see cref="RequestScope.None"/> when no role gives a scope: nothing is visible.</returns>
    RequestScope ResolveRequests();

    /// <summary>The change requests a command acts on; a request outside it reads as not found.</summary>
    /// <param name="verifiedRoles">What <see cref="IActionGuard.DemandAsync"/> returned for the command.</param>
    /// <returns><see cref="RequestScope.None"/> when no role gives a scope: nothing is visible.</returns>
    RequestScope ResolveRequests(IEnumerable<string> verifiedRoles);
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

    /// <summary>
    /// A role missing here sees no request (deny by default): a Viewer reads only the inventory (docs/23 §5). Approvers decide
    /// on any project's request.
    /// </summary>
    public static FrozenDictionary<string, RequestScopeKind> RequestRows { get; } = new Dictionary<string, RequestScopeKind>(StringComparer.Ordinal)
    {
        [AppRoles.Admin] = RequestScopeKind.All,
        [AppRoles.Approver] = RequestScopeKind.All,
        [AppRoles.BackupApprover] = RequestScopeKind.All,
        [AppRoles.Requester] = RequestScopeKind.Member,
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

    public RequestScope ResolveRequests() => ResolveRequests(user.Roles);

    public RequestScope ResolveRequests(IEnumerable<string> verifiedRoles)
    {
        ArgumentNullException.ThrowIfNull(verifiedRoles);
        var scope = RequestScope.None;
        foreach (var role in verifiedRoles)
        {
            scope = scope.Union(VisibilityTable.RequestRows.GetValueOrDefault(role) switch
            {
                RequestScopeKind.All => RequestScope.All,
                RequestScopeKind.Member => RequestScope.Member(user.ObjectId),
                _ => RequestScope.None,
            });
        }

        return scope;
    }
}
