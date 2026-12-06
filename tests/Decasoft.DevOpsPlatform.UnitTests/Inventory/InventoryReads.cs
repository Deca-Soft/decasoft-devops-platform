using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

/// <summary>The page's read services over a fake store, for a user with <c>roles</c> and the role table's scope.</summary>
internal static class InventoryReads
{
    public static InventoryQueries Queries(FakeInventoryStore store, params string[] roles)
    {
        var user = new FakeCurrentUser(roles);
        return new InventoryQueries(store, store, store, new RoleAuthorizer(user), new VisibleScopeResolver(user));
    }

    public static InventoryScanRequests ScanRequests(FakeInventoryStore store, IInventorySyncTrigger trigger, IActionGuard guard, params string[] roles)
    {
        var user = new FakeCurrentUser(roles);
        return new InventoryScanRequests(trigger, store, store, store, new RoleAuthorizer(user), guard, new VisibleScopeResolver(user));
    }
}
