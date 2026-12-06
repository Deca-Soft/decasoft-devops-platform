using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class RemovalApprovalTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");

    private readonly FakeInventoryStore _store = new();
    private readonly FakeTimeProvider _time = new(Start);

    [TestMethod]
    public async Task ARefusedScanLeavesARefusalThePageListsWithItsCounts()
    {
        await RunAsync(("rg-a", 10));

        await RunAsync(("rg-a", 4));

        var listed = await ListAsync(AppRoles.Viewer);
        var refusal = Assert.ContainsSingle(listed.Refusals);
        Assert.AreEqual("GroupScan|rg-a|10|6|Refused", $"{refusal.Guard}|{refusal.ResourceGroup}|{refusal.Total}|{refusal.Removing}|{refusal.Status}");
        Assert.AreEqual(Subscription, refusal.SubscriptionId);
        Assert.IsFalse(listed.CanApprove, "A Viewer can't approve.");
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, LatestScan("rg-a").FailureCode);
        Assert.HasCount(10, _store.Items);
    }

    [TestMethod]
    public async Task AnApprovedRemovalIsCarriedOutByTheNextRunAndBothStepsAreAudited()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var refusal = (await ListAsync(AppRoles.Admin)).Refusals.Single();
        await ApproveAsync(refusal);

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsTrue(outcome.Succeeded);
        Assert.AreEqual(6, outcome.ItemsRemoved);
        Assert.HasCount(4, _store.Items);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Used, _store.Refusals.Single().Status);
        Assert.IsEmpty((await ListAsync(AppRoles.Viewer)).Refusals, "A used approval no longer shows.");
        Assert.AreEqual(
            $"{AuditEntry.InventoryRemovalApproved}|1|rg-a|10|6;{AuditEntry.InventoryRemovalApprovalUsed}|1|rg-a|10|6",
            string.Join(';', _store.Audit.Select(a => $"{a.Action}|{a.ActorUserId}|{a.ResourceGroup}|{a.Total}|{a.Removing}")));
        Assert.AreEqual(_store.Runs.Max(r => r.Id), _store.Audit[1].InventoryRunId, "The use names the run that deleted.");
    }

    [TestMethod]
    public async Task AnApprovalIsUsedOnceOnly()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());
        await RunAsync(("rg-a", 4));
        await RunAsync(("rg-a", 10));

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsFalse(outcome.Succeeded, "The same counts again need a new approval.");
        Assert.HasCount(10, _store.Items);
        Assert.HasCount(2, _store.Audit);
    }

    [TestMethod]
    public async Task AnApprovalForOtherCountsIsNotUsedAndIsDropped()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());

        var outcome = (await RunAsync(("rg-a", 3))).Single();

        Assert.IsFalse(outcome.Succeeded);
        Assert.HasCount(10, _store.Items, "Nothing was deleted.");
        var refusal = (await ListAsync(AppRoles.Viewer)).Refusals.Single();
        Assert.AreEqual("10|7|Refused", $"{refusal.Total}|{refusal.Removing}|{refusal.Status}", "Refused again with the new counts, waiting for a new approval.");
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(_store.Audit).Action, "No use is audited.");
    }

    [TestMethod]
    public async Task AnApprovalExpiresAfter24Hours()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());
        _time.Advance(InventoryRemovalRefusal.ApprovalLifetime);

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsFalse(outcome.Succeeded);
        Assert.HasCount(10, _store.Items);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Refused, _store.Refusals.Single().Status);
    }

    [TestMethod]
    public async Task AnApprovalExpiresWithTheNextRunEvenWhenThatRunCouldNotScanTheGroup()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());
        await RunAsync(failing: "rg-a", ("rg-a", 4));

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsFalse(outcome.Succeeded, "The run after next may not use it.");
        Assert.HasCount(10, _store.Items);
        Assert.HasCount(1, _store.Audit);
    }

    [TestMethod]
    public async Task AnApprovalGivenBeforeARunThatNeverReachedTheGroupIsNotUsedByTheRunAfter()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());
        await new InventoryRuns(_store, _store, _time).StartAsync(Guid.NewGuid(), CancellationToken.None);

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsFalse(outcome.Succeeded, "Another run started after the approval, so this run is not the next one.");
        Assert.HasCount(10, _store.Items);
    }

    [TestMethod]
    public async Task AGapInTheRunIdsDoesNotStopTheNextRunFromUsingTheApproval()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());
        _store.SkipRunIds(1000);

        var outcome = (await RunAsync(("rg-a", 4))).Single();

        Assert.IsTrue(outcome.Succeeded, "IDENTITY skips values after a restart; a skipped id is not a run.");
        Assert.HasCount(4, _store.Items);
    }

    [TestMethod]
    public async Task AnApprovalForOneGroupDoesNotCoverAnother()
    {
        await RunAsync(("rg-a", 10), ("rg-b", 10));
        await RunAsync(("rg-a", 4), ("rg-b", 4));
        var refusalOfA = (await ListAsync(AppRoles.Admin)).Refusals.Single(r => r.ResourceGroup == "rg-a");
        await ApproveAsync(refusalOfA);

        var outcomes = await RunAsync(("rg-a", 4), ("rg-b", 4));

        Assert.AreEqual("rg-a:True;rg-b:False", string.Join(';', outcomes.Select(o => $"{o.Scope.ResourceGroupName}:{o.Succeeded}")));
        Assert.AreEqual(10, _store.Items.Count(i => i.ResourceGroup == "rg-b"));
    }

    [TestMethod]
    public async Task AGuardThatPassesOnItsOwnClearsTheRefusal()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));

        await RunAsync(("rg-a", 10));

        Assert.IsEmpty((await ListAsync(AppRoles.Viewer)).Refusals);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Cleared, _store.Refusals.Single().Status);
    }

    [TestMethod]
    public async Task TheSameRefusalAgainKeepsItsVersionSoAnAdminCanStillApproveIt()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var seen = (await ListAsync(AppRoles.Admin)).Refusals.Single();

        await RunAsync(("rg-a", 4));

        await ApproveAsync(seen);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Approved, _store.Refusals.Single().Status);
    }

    [TestMethod]
    public async Task ApprovingARefusalThatChangedSinceItWasReadIsRefused()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var seen = (await ListAsync(AppRoles.Admin)).Refusals.Single();
        await RunAsync(("rg-a", 3));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ApproveAsync(seen));

        Assert.AreEqual(InventoryRemovalRefusal.VersionConflictCode, error.Code);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Refused, _store.Refusals.Single().Status);
        Assert.IsEmpty(_store.Audit);
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Viewer)]
    public async Task OnlyAnAdminMayApproveARemoval(string role)
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var seen = (await ListAsync(AppRoles.Admin)).Refusals.Single();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => ApproveAsync(seen, role));

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Refused, _store.Refusals.Single().Status);
        Assert.IsEmpty(_store.Audit);
        Assert.IsTrue((await ListAsync(AppRoles.Admin)).CanApprove);
    }

    [TestMethod]
    public async Task ARetriedApprovalWithTheSameKeyIsRecordedOnce()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var seen = (await ListAsync(AppRoles.Admin)).Refusals.Single();
        var key = Guid.NewGuid();
        await ApproveAsync(seen, approvalKey: key);

        await ApproveAsync(seen, approvalKey: key);

        Assert.HasCount(1, _store.Audit);
        Assert.AreEqual(key, _store.Audit.Single().CreationKey);
    }

    [TestMethod]
    public async Task AnUnconfiguredRemovalThatIsRefusedLeavesARefusalThePageLists()
    {
        await RunAsync(("rg-a", 1), ("rg-b", 10));

        await RunAsync([GroupA], ("rg-a", 1), ("rg-b", 10));

        var refusal = Assert.ContainsSingle((await ListAsync(AppRoles.Viewer)).Refusals);
        Assert.AreEqual("UnconfiguredGroups|11|10|Refused", $"{refusal.Guard}|{refusal.Total}|{refusal.Removing}|{refusal.Status}");
        Assert.IsNull(refusal.ResourceGroup);
        Assert.AreEqual(10, _store.Items.Count(i => i.ResourceGroup == "rg-b"), "Nothing was deleted.");
    }

    [TestMethod]
    public async Task AnApprovedUnconfiguredRemovalIsCarriedOutByTheNextRunAndAudited()
    {
        await RunAsync(("rg-a", 1), ("rg-b", 10));
        await RunAsync([GroupA], ("rg-a", 1), ("rg-b", 10));
        await ApproveAsync((await ListAsync(AppRoles.Admin)).Refusals.Single());

        await RunAsync([GroupA], ("rg-a", 1), ("rg-b", 10));

        Assert.IsFalse(_store.Items.Any(i => i.ResourceGroup == "rg-b"));
        Assert.AreEqual(InventoryRemovalRefusalStatus.Used, _store.Refusals.Single().Status);
        Assert.AreEqual(
            $"{AuditEntry.InventoryRemovalApproved}|UnconfiguredGroups|11|10;{AuditEntry.InventoryRemovalApprovalUsed}|UnconfiguredGroups|11|10",
            string.Join(';', _store.Audit.Select(a => $"{a.Action}|{a.RemovalGuard}|{a.Total}|{a.Removing}")));
    }

    [TestMethod]
    public async Task AnUnconfiguredRemovalThatPassesOnItsOwnClearsItsRefusal()
    {
        await RunAsync(("rg-a", 1), ("rg-b", 10));
        await RunAsync([GroupA], ("rg-a", 1), ("rg-b", 10));

        await RunAsync([GroupA, GroupB], ("rg-a", 1), ("rg-b", 10));

        Assert.IsEmpty((await ListAsync(AppRoles.Viewer)).Refusals);
    }

    [TestMethod]
    public void AnApprovalCoversOnlyItsCountsAndOnlyUntilItLapses()
    {
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, inventoryRunId: 1, Start);
        refusal.Approve(expectedVersion: 0, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 1, Start);

        Assert.IsTrue(refusal.Approves(10, 6, Start));
        Assert.IsFalse(refusal.Approves(10, 7, Start));
        Assert.IsFalse(refusal.Approves(11, 6, Start));
        Assert.IsFalse(refusal.Approves(10, 6, Start + InventoryRemovalRefusal.ApprovalLifetime));
        Assert.ThrowsExactly<DomainException>(() => refusal.Use(10, 7, inventoryRunId: 2, Start));
    }

    [TestMethod]
    public void EveryChangeToARefusalMovesItsVersion()
    {
        var refusal = InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), 20, 15, inventoryRunId: 1, Start);
        var versions = new List<int> { refusal.Version };

        refusal.Refuse(20, 16, inventoryRunId: 2, Start);
        versions.Add(refusal.Version);
        refusal.Approve(refusal.Version, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 2, Start);
        versions.Add(refusal.Version);
        refusal.Use(20, 16, inventoryRunId: 3, Start);
        versions.Add(refusal.Version);
        refusal.Refuse(20, 16, inventoryRunId: 4, Start);
        versions.Add(refusal.Version);
        refusal.Close(Start);
        versions.Add(refusal.Version);

        Assert.AreEqual("0,1,2,3,4,5", string.Join(',', versions));
    }

    [TestMethod]
    public void ALapsedApprovalCanBeGivenAgainButAUsedOneCannot()
    {
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, inventoryRunId: 1, Start);
        refusal.Approve(0, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 1, Start);

        refusal.Approve(refusal.Version, approvedByUserId: 8, Guid.NewGuid(), latestRunId: 3, Start + InventoryRemovalRefusal.ApprovalLifetime);
        refusal.Use(10, 6, inventoryRunId: 4, Start + InventoryRemovalRefusal.ApprovalLifetime);

        var error = Assert.ThrowsExactly<DomainException>(() => refusal.Approve(refusal.Version, 7, Guid.NewGuid(), 4, Start));
        Assert.AreEqual(InventoryRemovalRefusal.NotRefusedCode, error.Code);
        Assert.AreEqual(8, refusal.ApprovedByUserId);
    }

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(params (string Group, int Count)[] azure) =>
        RunAsync(failing: null, configured: null, azure);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IReadOnlyList<ResourceGroupScope> configured, params (string Group, int Count)[] azure) =>
        RunAsync(failing: null, configured, azure);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(string failing, params (string Group, int Count)[] azure) =>
        RunAsync(failing, configured: null, azure);

    private async Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(string? failing, IReadOnlyList<ResourceGroupScope>? configured, (string Group, int Count)[] azure)
    {
        var reader = new FakeGroupsInventoryReader(azure.ToDictionary(g => g.Group, g => g.Count, StringComparer.Ordinal))
        {
            Failing = failing is null ? new HashSet<string>() : new HashSet<string> { failing },
        };
        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);
        var runner = new FakeOperationRunner(sync, new InventoryScanner(reader), new InventoryRuns(_store, _store, _time), new InventoryRetention(_store, _store, _time), TestLeases.For(_time));
        var coordinator = new InventorySyncCoordinator(runner, _time, NullLogger<InventorySyncCoordinator>.Instance);
        var scopes = configured ?? [.. azure.Select(g => ResourceGroupScope.Create(Subscription, g.Group))];
        var result = await coordinator.RunAsync(scopes, TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(15));
        return result.Outcomes;
    }

    private Task<InventoryRemovalRefusalsDto> ListAsync(string role) => Approvals(role).ListOpenAsync(CancellationToken.None);

    private Task ApproveAsync(InventoryRemovalRefusalDto refusal, string role = AppRoles.Admin, Guid? approvalKey = null) =>
        Approvals(role).ApproveAsync(refusal.InventoryRemovalRefusalId, refusal.Version, approvalKey ?? Guid.NewGuid(), CancellationToken.None);

    private InventoryRemovalApprovals Approvals(string role)
    {
        var user = new FakeCurrentUser(role);
        return new InventoryRemovalApprovals(_store, _store, _store, _store, new RoleAuthorizer(user), user, _time);
    }

    private InventoryScan LatestScan(string group) => _store.Scans.Where(s => s.ResourceGroup == group).MaxBy(s => s.Id)!;
}
