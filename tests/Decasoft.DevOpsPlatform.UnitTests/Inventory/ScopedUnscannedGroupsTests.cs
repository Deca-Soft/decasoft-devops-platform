using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// The unscanned-groups line names only groups the user may see (DOP-76), checked in chunks of the read's cap.
[TestClass]
public sealed class ScopedUnscannedGroupsTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = new FakeCurrentUser().ObjectId;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero));

    [TestMethod]
    [DataRow(AppRoles.Requester, "rg-a")]
    [DataRow(AppRoles.Viewer, "rg-a")]
    [DataRow(AppRoles.Approver, "rg-a;rg-b")]
    [DataRow(AppRoles.BackupApprover, "rg-a;rg-b")]
    [DataRow(AppRoles.Admin, "rg-a;rg-b;rg-c")]
    public async Task EachRoleIsToldOnlyAboutTheUnscannedGroupsItSees(string role, string expected)
    {
        var store = new FakeInventoryStore();
        Map(store, projectId: 1, "rg-a");
        Map(store, projectId: 2, "rg-b");
        store.Members.Add((1, Member));
        await RunElsewhereAsync(store);

        var unscanned = await ListAsync(store, role, Groups("rg-a", "rg-b", "rg-c"));

        Assert.AreEqual(expected, string.Join(';', unscanned.Groups.Select(g => g.ResourceGroup)));
        Assert.IsFalse(unscanned.MoreConfiguredThanChecked);
    }

    [TestMethod]
    public async Task AMembersGroupsPastTheFirstHundredConfiguredAreStillChecked()
    {
        var store = new FakeInventoryStore();
        Map(store, projectId: 1, [.. Names(120, 5)]);
        store.Members.Add((1, Member));
        await RunElsewhereAsync(store);

        var unscanned = await ListAsync(store, AppRoles.Requester, Groups([.. Names(0, 150)]));

        Assert.AreEqual(string.Join(';', Names(120, 5)), string.Join(';', unscanned.Groups.Select(g => g.ResourceGroup)));
        Assert.IsFalse(unscanned.MoreConfiguredThanChecked, "All 150 configured groups were checked against the member's scope.");
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.Admin)]
    public async Task MoreVisibleGroupsThanTheReadChecksAreSaidToBeMore(string role)
    {
        var store = new FakeInventoryStore();
        Map(store, projectId: 1, [.. Names(0, 130)]);
        await RunElsewhereAsync(store);

        var unscanned = await ListAsync(store, role, Groups([.. Names(0, 150)]));

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount, unscanned.Groups);
        Assert.IsTrue(unscanned.MoreConfiguredThanChecked);
    }

    [TestMethod]
    public async Task AViewerInNoProjectIsToldNothing()
    {
        var store = new FakeInventoryStore();
        Map(store, projectId: 1, "rg-a");
        await RunElsewhereAsync(store);

        var unscanned = await ListAsync(store, AppRoles.Viewer, Groups("rg-a"));

        Assert.IsEmpty(unscanned.Groups);
        Assert.IsFalse(unscanned.MoreConfiguredThanChecked);
    }

    private static IEnumerable<string> Names(int from, int count) => Enumerable.Range(from, count).Select(i => $"rg-{i:000}");

    private static ResourceGroupScope[] Groups(params string[] names) => [.. names.Select(n => ResourceGroupScope.Create(Subscription, n))];

    private static void Map(FakeInventoryStore store, int projectId, params string[] groups) =>
        store.Environments.AddRange(groups.Select(g => (projectId, new InventoryGroupKey(Subscription, g))));

    // A finished run that scanned a group none of the tests configure, so every configured group has no record yet.
    private async Task RunElsewhereAsync(FakeInventoryStore store)
    {
        var reader = new FakeGroupsInventoryReader(new Dictionary<string, int> { ["rg-elsewhere"] = 1 });
        var coordinator = new InventorySyncCoordinator(
            new FakeOperationRunner(new InventorySync(store, store, store, store, store, store, _time), new InventoryScanner(reader), new InventoryRuns(store, store, _time), new InventoryRetention(store, store, _time), TestLeases.For(_time)),
            _time,
            NullLogger<InventorySyncCoordinator>.Instance);
        await coordinator.RunAsync([ResourceGroupScope.Create(Subscription, "rg-elsewhere")], TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
    }

    private static Task<InventoryUnscannedGroupsDto> ListAsync(FakeInventoryStore store, string role, ResourceGroupScope[] configured) =>
        InventoryReads.ScanRequests(store, new ConfiguredTrigger(configured), new ReadsOnlyGuard(), role).ListUnscannedGroupsAsync(CancellationToken.None);

    private sealed class ConfiguredTrigger(IReadOnlyList<ResourceGroupScope> configured) : IInventorySyncTrigger
    {
        public bool IsConfigured => configured.Count > 0;

        public IReadOnlyList<ResourceGroupScope> ConfiguredGroups => configured;

        public void RequestScan() => throw new NotSupportedException("These tests never scan.");
    }

    private sealed class ReadsOnlyGuard : IActionGuard
    {
        public Task DemandAsync(AppAction action, CancellationToken cancellationToken) => throw new NotSupportedException("These tests only read.");
    }
}
