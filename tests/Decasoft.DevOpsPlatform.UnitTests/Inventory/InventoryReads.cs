using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

/// <summary>The page's read services over a fake store, for a user with <c>roles</c> and the role table's scope.</summary>
internal static class InventoryReads
{
    public static InventoryQueries Queries(FakeInventoryStore store, params string[] roles)
    {
        var user = new FakeCurrentUser(roles);
        return new InventoryQueries(store, store, store, new RoleAuthorizer(user), new VisibleScopeResolver(user));
    }

    /// <summary>What the sync scans: <paramref name="configured"/> and the store's environments.</summary>
    public static InventoryGroups Groups(FakeInventoryStore store, IReadOnlyList<ResourceGroupScope> configured) =>
        new(new InventoryConfiguredGroups(configured), store, NullLogger<InventoryGroups>.Instance);

    public static InventoryScanRequests ScanRequests(FakeInventoryStore store, IReadOnlyList<ResourceGroupScope> configured, IActionGuard guard, params string[] roles)
    {
        var user = new FakeCurrentUser(roles);
        return new InventoryScanRequests(new NoScans(), Groups(store, configured), store, store, store, new RoleAuthorizer(user), guard, new VisibleScopeResolver(user));
    }

    private sealed class NoScans : IInventorySyncTrigger
    {
        public void RequestScan() => throw new NotSupportedException("These tests only read.");
    }
}
