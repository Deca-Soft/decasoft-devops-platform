using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// What the Inventory page waits on after Scan now when no run end reaches it: every group's newest record and its run.
[TestClass]
public sealed class ScanProgressTests
{
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Member = new FakeCurrentUser().ObjectId;

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero));

    [TestMethod]
    public async Task EachGroupComesWithItsNewestRecordsRunStartAndStateAndAGroupWithNoRecordComesEmpty()
    {
        var store = new FakeInventoryStore();
        await RunAsync(store, failing: ["rg-b"], "rg-a", "rg-b");

        var progress = await ProgressAsync(store, AppRoles.Admin, Groups("rg-a", "rg-b", "rg-c"));

        Assert.AreEqual(1, progress.LatestRunId);
        CollectionAssert.AreEqual(
            new[]
            {
                new InventoryGroupProgressDto(Subscription, "rg-a", 1, _time.GetUtcNow(), InventoryScanStatus.Completed),
                new InventoryGroupProgressDto(Subscription, "rg-b", 1, _time.GetUtcNow(), InventoryScanStatus.Failed),
                new InventoryGroupProgressDto(Subscription, "rg-c", null, null, null),
            },
            progress.Groups.ToArray());
        Assert.IsFalse(progress.MoreThanChecked);
    }

    [TestMethod]
    public async Task AMemberIsToldOnlyAboutTheGroupsItSees()
    {
        var store = new FakeInventoryStore();
        Map(store, projectId: 1, "rg-a");
        Map(store, projectId: 2, "rg-b");
        store.Members.Add((1, Member));
        await RunAsync(store, failing: [], "rg-a", "rg-b");

        var progress = await ProgressAsync(store, AppRoles.Requester, []);

        Assert.AreEqual("rg-a", Assert.ContainsSingle(progress.Groups).ResourceGroup);
    }

    [TestMethod]
    public async Task MoreGroupsThanTheReadChecksAreCappedAndSaidToBeMore()
    {
        var store = new FakeInventoryStore();

        var progress = await ProgressAsync(store, AppRoles.Admin, Groups([.. Enumerable.Range(0, 150).Select(i => $"rg-{i:000}")]));

        Assert.HasCount(InventoryScan.LatestPerGroupMaxCount, progress.Groups);
        Assert.AreEqual("rg-000", progress.Groups[0].ResourceGroup);
        Assert.IsTrue(progress.MoreThanChecked);
    }

    [TestMethod]
    public async Task AUserWithNoAppRoleIsRefused()
    {
        var store = new FakeInventoryStore();

        await Assert.ThrowsExactlyAsync<DomainException>(() => ProgressAsync(store, role: null, Groups("rg-a")));
    }

    [TestMethod]
    public async Task TheLatestRunIdIsTheNewestRunsAndZeroBeforeTheFirst()
    {
        var store = new FakeInventoryStore();
        var before = await ScanRequests(store, AppRoles.Viewer).GetLatestRunIdAsync(CancellationToken.None);
        await RunAsync(store, failing: [], "rg-a");
        await RunAsync(store, failing: [], "rg-a");

        var after = await ScanRequests(store, AppRoles.Viewer).GetLatestRunIdAsync(CancellationToken.None);

        Assert.AreEqual(0, before);
        Assert.AreEqual(2, after);
    }

    [TestMethod]
    public async Task TheLatestRunIdIsRefusedToAUserWithNoAppRole()
    {
        var store = new FakeInventoryStore();

        await Assert.ThrowsExactlyAsync<DomainException>(() => ScanRequests(store, role: null).GetLatestRunIdAsync(CancellationToken.None));
    }

    private static InventoryScanRequests ScanRequests(FakeInventoryStore store, string? role) =>
        InventoryReads.ScanRequests(store, Groups("rg-a"), new ReadsOnlyGuard(), role is null ? [] : [role]);

    private static ResourceGroupScope[] Groups(params string[] names) => [.. names.Select(n => ResourceGroupScope.Create(Subscription, n))];

    private static void Map(FakeInventoryStore store, int projectId, params string[] groups) =>
        store.Environments.AddRange(groups.Select(g => (projectId, new InventoryGroupKey(Subscription, g))));

    private async Task RunAsync(FakeInventoryStore store, string[] failing, params string[] groups)
    {
        var reader = new FakeGroupsInventoryReader(groups.ToDictionary(g => g, _ => 1)) { Failing = new HashSet<string>(failing) };
        var coordinator = new InventorySyncCoordinator(
            new FakeOperationRunner(new InventorySync(store, store, store, store, store, store, _time), new InventoryScanner(reader), new InventoryRuns(store, store, _time), new InventoryRetention(store, store, _time), TestLeases.For(_time)),
            _time,
            NullLogger<InventorySyncCoordinator>.Instance);
        await coordinator.RunAsync(Groups(groups), TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
    }

    private static Task<InventoryScanProgressDto> ProgressAsync(FakeInventoryStore store, string? role, ResourceGroupScope[] configured) =>
        InventoryReads.ScanRequests(store, configured, new ReadsOnlyGuard(), role is null ? [] : [role]).GetScanProgressAsync(CancellationToken.None);

    private sealed class ReadsOnlyGuard : IActionGuard
    {
        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken) => throw new NotSupportedException("These tests only read.");
    }
}
