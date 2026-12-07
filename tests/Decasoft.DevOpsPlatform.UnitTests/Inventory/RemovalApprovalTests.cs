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

        var listed = await ListAsync(AppRoles.Admin);
        var refusal = Assert.ContainsSingle(listed.Refusals);
        Assert.AreEqual("GroupScan|rg-a|10|6|Refused", $"{refusal.Guard}|{refusal.ResourceGroup}|{refusal.Total}|{refusal.Removing}|{refusal.Status}");
        Assert.AreEqual(Subscription, refusal.SubscriptionId);
        Assert.IsTrue(listed.CanApprove);
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, LatestScan("rg-a").FailureCode);
        Assert.HasCount(10, _store.Items);
    }

    // A refusal names a group and its counts, which another role may not see (Sebs, DOP-76).
    [TestMethod]
    [DataRow(AppRoles.Viewer)]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    public async Task OnlyAnAdminIsShownTheRefusals(string role)
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        Assert.HasCount(1, (await ListAsync(AppRoles.Admin)).Refusals, "Arranged: rg-a's scan was refused.");

        var listed = await ListAsync(role);

        Assert.IsEmpty(listed.Refusals);
        Assert.IsFalse(listed.CanApprove);
        Assert.IsFalse(listed.MoreThanListed);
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
        Assert.IsEmpty((await ListAsync(AppRoles.Admin)).Refusals, "A used approval no longer shows.");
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
        var refusal = (await ListAsync(AppRoles.Admin)).Refusals.Single();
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

        Assert.IsEmpty((await ListAsync(AppRoles.Admin)).Refusals);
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

    // The guard runs before the transaction: when Entra ID refuses, nothing is read for update, approved or audited.
    [TestMethod]
    public async Task AnAdminEntraIdNoLongerAllowsApprovesNothing()
    {
        await RunAsync(("rg-a", 10));
        await RunAsync(("rg-a", 4));
        var seen = (await ListAsync(AppRoles.Admin)).Refusals.Single();
        var refusing = new RefusingGuard();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Approvals(AppRoles.Admin, refusing).ApproveAsync(seen.InventoryRemovalRefusalId, seen.Version, Guid.NewGuid(), CancellationToken.None));

        Assert.AreEqual(AuthErrorCodes.AccountRevoked, error.Code);
        Assert.AreEqual(AppAction.ApproveInventoryRemoval, refusing.Demanded);
        Assert.AreEqual(InventoryRemovalRefusalStatus.Refused, _store.Refusals.Single().Status);
        Assert.IsEmpty(_store.Audit);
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

        var refusal = Assert.ContainsSingle((await ListAsync(AppRoles.Admin)).Refusals);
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

        Assert.IsEmpty((await ListAsync(AppRoles.Admin)).Refusals);
    }

    [TestMethod]
    public void AnApprovalCoversOnlyItsRemovalAndOnlyUntilItLapses()
    {
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, HashA, inventoryRunId: 1, Start);
        refusal.Approve(expectedVersion: 0, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 1, Start);

        Assert.IsTrue(refusal.CanUse(HashA, inventoryRunId: 2, anotherRunSinceApproval: false, Start));
        Assert.IsFalse(refusal.CanUse(HashB, inventoryRunId: 2, anotherRunSinceApproval: false, Start), "Other rows with the same counts.");
        Assert.IsFalse(refusal.CanUse(HashA, inventoryRunId: 2, anotherRunSinceApproval: false, Start + InventoryRemovalRefusal.ApprovalLifetime));
        Assert.ThrowsExactly<DomainException>(() => refusal.Use(HashB, inventoryRunId: 2, anotherRunSinceApproval: false, Start));
    }

    [TestMethod]
    public void OnlyTheRunOfTheApprovalOrTheOneAfterItMayUseIt()
    {
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, HashA, inventoryRunId: 4, Start);
        refusal.Approve(expectedVersion: 0, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 5, Start);

        Assert.IsTrue(refusal.CanUse(HashA, inventoryRunId: 5, anotherRunSinceApproval: false, Start), "The run under way when the Admin approved.");
        Assert.IsTrue(refusal.CanUse(HashA, inventoryRunId: 1005, anotherRunSinceApproval: false, Start), "The next run, after an IDENTITY gap.");
        Assert.IsFalse(refusal.CanUse(HashA, inventoryRunId: 4, anotherRunSinceApproval: false, Start), "A run older than the approval.");
        var error = Assert.ThrowsExactly<DomainException>(() => refusal.Use(HashA, inventoryRunId: 7, anotherRunSinceApproval: true, Start));
        Assert.AreEqual(InventoryRemovalRefusalStatus.Approved, refusal.Status, error.Message);
    }

    [TestMethod]
    public void ARefusalWithoutAKnownRemovalCantBeApproved()
    {
        var noGroups = InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), InventoryRemovalRefusalReason.NoGroupConfigured, 3, 0, null, null, inventoryRunId: 1, Start);
        var tooLarge = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, removalHash: null, inventoryRunId: 1, Start);

        Assert.AreEqual(InventoryRemovalRefusal.NotApprovableCode, Assert.ThrowsExactly<DomainException>(() => noGroups.Approve(0, 7, Guid.NewGuid(), 1, Start)).Code);
        Assert.AreEqual(InventoryRemovalRefusal.NotApprovableCode, Assert.ThrowsExactly<DomainException>(() => tooLarge.Approve(0, 7, Guid.NewGuid(), 1, Start)).Code);
    }

    [TestMethod]
    public void TheGroupsHashIgnoresOrderAndNameCaseButNotWhichGroups()
    {
        var b = new InventoryGroupCount(Subscription, "rg-b", 10);
        var c = new InventoryGroupCount(Subscription, "rg-c", 10);

        CollectionAssert.AreEqual(InventoryRemovalRefusal.HashGroups([b, c]), InventoryRemovalRefusal.HashGroups([c with { ResourceGroup = "RG-C" }, b]));
        CollectionAssert.AreNotEqual(InventoryRemovalRefusal.HashGroups([b]), InventoryRemovalRefusal.HashGroups([c]), "Another group with the same row count.");
        CollectionAssert.AreNotEqual(InventoryRemovalRefusal.HashGroups([b]), InventoryRemovalRefusal.HashGroups([b with { Rows = 11 }]));
    }

    [TestMethod]
    public void EveryChangeToARefusalMovesItsVersion()
    {
        var refusal = InventoryRemovalRefusal.ForUnconfiguredGroups(Guid.NewGuid(), InventoryRemovalRefusalReason.Implausible, 20, 15, HashA, "a", inventoryRunId: 1, Start);
        var versions = new List<int> { refusal.Version };

        refusal.Refuse(InventoryRemovalRefusalReason.Implausible, 21, 15, HashA, "a", inventoryRunId: 2, Start);
        versions.Add(refusal.Version);
        refusal.Refuse(InventoryRemovalRefusalReason.Implausible, 20, 16, HashB, "b", inventoryRunId: 2, Start);
        versions.Add(refusal.Version);
        refusal.Approve(refusal.Version, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 2, Start);
        versions.Add(refusal.Version);
        refusal.Use(HashB, inventoryRunId: 3, anotherRunSinceApproval: false, Start);
        versions.Add(refusal.Version);
        refusal.Refuse(InventoryRemovalRefusalReason.Implausible, 20, 16, HashB, "b", inventoryRunId: 4, Start);
        versions.Add(refusal.Version);
        refusal.Close(Start);
        versions.Add(refusal.Version);

        Assert.AreEqual("0,0,1,2,3,4,5", string.Join(',', versions), "The same removal refused again changes nothing, whatever the total around it.");
    }

    [TestMethod]
    public void AnApprovalsUseInARunHasOneLedgerKeySoTheUniqueIndexRefusesASecondRow()
    {
        var approvalKey = Guid.NewGuid();
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, HashA, inventoryRunId: 1, Start);
        refusal.Approve(0, approvedByUserId: 7, approvalKey, latestRunId: 1, Start);
        refusal.Use(HashA, inventoryRunId: 2, anotherRunSinceApproval: false, Start);

        var first = AuditEntry.RemovalApprovalUsed(refusal, inventoryRunId: 2, Start).CreationKey;
        var again = AuditEntry.RemovalApprovalUsed(refusal, inventoryRunId: 2, Start).CreationKey;
        var inAnotherRun = AuditEntry.RemovalApprovalUsed(refusal, inventoryRunId: 3, Start).CreationKey;

        Assert.AreEqual(first, again, "A re-run of the same use writes the same key.");
        Assert.AreNotEqual(first, inAnotherRun);
        Assert.AreNotEqual(approvalKey, first, "The approval's own ledger row has the approval key.");
        Assert.AreNotEqual(Guid.Empty, first);
    }

    [TestMethod]
    public void ALapsedApprovalCanBeGivenAgainButAUsedOneCannot()
    {
        var refusal = InventoryRemovalRefusal.ForGroupScan(Guid.NewGuid(), Subscription, "rg-a", 10, 6, HashA, inventoryRunId: 1, Start);
        refusal.Approve(0, approvedByUserId: 7, Guid.NewGuid(), latestRunId: 1, Start);

        refusal.Approve(refusal.Version, approvedByUserId: 8, Guid.NewGuid(), latestRunId: 3, Start + InventoryRemovalRefusal.ApprovalLifetime);
        refusal.Use(HashA, inventoryRunId: 4, anotherRunSinceApproval: false, Start + InventoryRemovalRefusal.ApprovalLifetime);

        var error = Assert.ThrowsExactly<DomainException>(() => refusal.Approve(refusal.Version, 7, Guid.NewGuid(), 4, Start));
        Assert.AreEqual(InventoryRemovalRefusal.NotRefusedCode, error.Code);
        Assert.AreEqual(8, refusal.ApprovedByUserId);
    }

    private static readonly byte[] HashA = InventoryRemovalRefusal.HashRows([InventoryItem.HashResourceId("/a")]);
    private static readonly byte[] HashB = InventoryRemovalRefusal.HashRows([InventoryItem.HashResourceId("/b")]);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(params (string Group, int Count)[] azure) =>
        RunAsync(failing: null, configured: null, azure);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IReadOnlyList<ResourceGroupScope> configured, params (string Group, int Count)[] azure) =>
        RunAsync(failing: null, configured, azure);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(string failing, params (string Group, int Count)[] azure) =>
        RunAsync(failing, configured: null, azure);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(string? failing, IReadOnlyList<ResourceGroupScope>? configured, (string Group, int Count)[] azure) =>
        RunAsync(
            new FakeGroupsInventoryReader(azure.ToDictionary(g => g.Group, g => g.Count, StringComparer.Ordinal))
            {
                Failing = failing is null ? new HashSet<string>() : new HashSet<string> { failing },
            },
            configured ?? [.. azure.Select(g => ResourceGroupScope.Create(Subscription, g.Group))]);

    private async Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IInventoryReader reader, IReadOnlyList<ResourceGroupScope> scopes)
    {
        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);
        var runner = new FakeOperationRunner(sync, new InventoryScanner(reader), new InventoryRuns(_store, _store, _time), new InventoryRetention(_store, _store, _time), TestLeases.For(_time));
        var coordinator = new InventorySyncCoordinator(runner, _time, NullLogger<InventorySyncCoordinator>.Instance);
        var result = await coordinator.RunAsync(scopes, TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(15));
        return result.Outcomes;
    }

    private Task<InventoryRemovalRefusalsDto> ListAsync(string role) => Approvals(role).ListOpenAsync(CancellationToken.None);

    private Task ApproveAsync(InventoryRemovalRefusalDto refusal, string role = AppRoles.Admin, Guid? approvalKey = null) =>
        Approvals(role).ApproveAsync(refusal.InventoryRemovalRefusalId, refusal.Version, approvalKey ?? Guid.NewGuid(), CancellationToken.None);

    private InventoryRemovalApprovals Approvals(string role, IActionGuard? guard = null)
    {
        var user = new FakeCurrentUser(role);
        return new InventoryRemovalApprovals(_store, _store, _store, _store, new RoleAuthorizer(user), guard ?? new TokenRoleGuard(user), user, _time);
    }

private sealed class RefusingGuard : IActionGuard
    {
        public AppAction? Demanded { get; private set; }

        public Task<IReadOnlyList<string>> DemandAsync(AppAction action, CancellationToken cancellationToken)
        {
            Demanded = action;
            return Task.FromException<IReadOnlyList<string>>(new DomainException(AuthErrorCodes.AccountRevoked, DomainErrorKind.Forbidden, "Entra ID no longer allows it."));
        }
    }

    private InventoryScan LatestScan(string group) => _store.Scans.Where(s => s.ResourceGroup == group).MaxBy(s => s.Id)!;
}

[TestClass]
public sealed class RemovalApprovalBindingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ResourceGroupScope GroupA = ResourceGroupScope.Create(Subscription, "rg-a");
    private static readonly ResourceGroupScope GroupB = ResourceGroupScope.Create(Subscription, "rg-b");

    private readonly FakeInventoryStore _store = new();
    private readonly FakeTimeProvider _time = new(Start);

    [TestMethod]
    public async Task OtherMissingResourcesWithTheSameCountsAreNotCoveredByTheApproval()
    {
        await RunWithSitesAsync(0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
        await RunWithSitesAsync(0, 1, 2, 3);
        await ApproveOnlyRefusalAsync();

        var outcome = (await RunWithSitesAsync(0, 1, 2, 9)).Single();

        Assert.IsFalse(outcome.Succeeded, "Still 6 of 10, but not the 6 the Admin approved.");
        Assert.HasCount(10, _store.Items);
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(_store.Audit).Action);
    }

    [TestMethod]
    public async Task TheSameMissingResourcesAreCoveredByTheApproval()
    {
        await RunWithSitesAsync(0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
        await RunWithSitesAsync(0, 1, 2, 3);
        await ApproveOnlyRefusalAsync();

        var outcome = (await RunWithSitesAsync(0, 1, 2, 3)).Single();

        Assert.IsTrue(outcome.Succeeded);
        Assert.HasCount(4, _store.Items);
    }

    [TestMethod]
    public async Task AnUnconfiguredApprovalStillHoldsWhenAConfiguredGroupGrows()
    {
        await RunAsync([GroupA, GroupB], ("rg-a", 1), ("rg-b", 10));
        await RunAsync([GroupA], ("rg-a", 1), ("rg-b", 10));
        await ApproveOnlyRefusalAsync();

        await RunAsync([GroupA], ("rg-a", 2), ("rg-b", 10));

        Assert.IsFalse(_store.Items.Any(i => i.ResourceGroup == "rg-b"), "The approved groups are the same; only the inventory around them grew.");
        Assert.HasCount(2, _store.Audit);
    }

    [TestMethod]
    public async Task AnApprovedRemovalThatWouldDeleteAnotherNumberOfRowsRollsBackItsUseAndAudit()
    {
        await RunWithSitesAsync(0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
        await RunWithSitesAsync(0, 1, 2, 3);
        await ApproveOnlyRefusalAsync();
        _store.BeforeDeleteNotSeen = scanId => _store.Items.First(i => i.LastScanId < scanId).MarkSeen(scanId, _time.GetUtcNow());

        var outcome = (await RunWithSitesAsync(0, 1, 2, 3)).Single();

        Assert.IsFalse(outcome.Succeeded);
        Assert.HasCount(10, _store.Items, "Nothing was deleted.");
        Assert.AreEqual(AuditEntry.InventoryRemovalApproved, Assert.ContainsSingle(_store.Audit).Action, "The use was rolled back with the delete.");
        Assert.AreNotEqual(InventoryRemovalRefusalStatus.Used, _store.Refusals.Single().Status);
    }

    [TestMethod]
    public async Task AGroupRemovedFromTheConfigurationLeavesTheOpenRefusals()
    {
        await RunAsync([GroupA, GroupB], ("rg-a", 10), ("rg-b", 10));
        await RunAsync([GroupA, GroupB], ("rg-a", 10), ("rg-b", 4));
        Assert.HasCount(1, (await ListAsync()).Refusals, "Arranged: rg-b's scan was refused.");

        await RunAsync([GroupA], ("rg-a", 10));

        Assert.IsFalse(_store.Items.Any(i => i.ResourceGroup == "rg-b"));
        Assert.IsEmpty((await ListAsync()).Refusals, "rg-b is gone, so its refusal has nothing left to approve.");
    }

    [TestMethod]
    public async Task RemovingWithNoGroupConfiguredLeavesARefusalThePageLists()
    {
        await RunAsync([GroupA], ("rg-a", 2));
        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);

        await Assert.ThrowsExactlyAsync<DomainException>(() => sync.RemoveUnconfiguredGroupsAsync([], inventoryRunId: 1, CancellationToken.None));

        var refusal = Assert.ContainsSingle((await ListAsync()).Refusals);
        Assert.AreEqual(InventoryRemovalGuard.UnconfiguredGroups, refusal.Guard);
        Assert.HasCount(2, _store.Items);
    }

    [TestMethod]
    public async Task RemovingWithTooManyGroupsLeavesARefusalThePageLists()
    {
        for (var n = 0; n < InventoryItem.GroupsMaxCount; n++)
        {
            _store.Items.Add(InventoryItem.Create(
                $"/subscriptions/{Subscription}/resourceGroups/rg-{n}/providers/Microsoft.Web/sites/site", Subscription, $"rg-{n}",
                "site", "Microsoft.Web/sites", "westeurope", "{}", scanId: 1, Start));
        }

        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);

        await Assert.ThrowsExactlyAsync<DomainException>(() => sync.RemoveUnconfiguredGroupsAsync([GroupA], inventoryRunId: 1, CancellationToken.None));

        Assert.AreEqual(InventoryRemovalGuard.UnconfiguredGroups, Assert.ContainsSingle((await ListAsync()).Refusals).Guard);
        Assert.HasCount(InventoryItem.GroupsMaxCount, _store.Items);
    }

    private Task<IReadOnlyList<InventoryScanOutcome>> RunWithSitesAsync(params int[] sites) => RunAsync(new PickedSitesReader(sites), [GroupA]);

    private Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IReadOnlyList<ResourceGroupScope> configured, params (string Group, int Count)[] azure) =>
        RunAsync(new FakeGroupsInventoryReader(azure.ToDictionary(g => g.Group, g => g.Count, StringComparer.Ordinal)), configured);

    private async Task<IReadOnlyList<InventoryScanOutcome>> RunAsync(IInventoryReader reader, IReadOnlyList<ResourceGroupScope> scopes)
    {
        var sync = new InventorySync(_store, _store, _store, _store, _store, _store, _time);
        var runner = new FakeOperationRunner(sync, new InventoryScanner(reader), new InventoryRuns(_store, _store, _time), new InventoryRetention(_store, _store, _time), TestLeases.For(_time));
        var coordinator = new InventorySyncCoordinator(runner, _time, NullLogger<InventorySyncCoordinator>.Instance);
        var result = await coordinator.RunAsync(scopes, TimeSpan.FromDays(30), TestLeases.Timing, CancellationToken.None);
        _time.Advance(TimeSpan.FromMinutes(15));
        return result.Outcomes;
    }

    private Task<InventoryRemovalRefusalsDto> ListAsync() => Approvals().ListOpenAsync(CancellationToken.None);

    private async Task ApproveOnlyRefusalAsync()
    {
        var refusal = (await ListAsync()).Refusals.Single();
        await Approvals().ApproveAsync(refusal.InventoryRemovalRefusalId, refusal.Version, Guid.NewGuid(), CancellationToken.None);
    }

    private InventoryRemovalApprovals Approvals()
    {
        var user = new FakeCurrentUser(AppRoles.Admin);
        return new InventoryRemovalApprovals(_store, _store, _store, _store, new RoleAuthorizer(user), new TokenRoleGuard(user), user, _time);
    }

    private sealed class PickedSitesReader(int[] sites) : IInventoryReader
    {
        public Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
        {
            IReadOnlyList<InventoryResource> resources = [.. sites.Select(n => new InventoryResource(
                $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}/providers/Microsoft.Web/sites/site-{n}",
                $"{scope.ResourceGroupName.ToLowerInvariant()}-{n}",
                "Microsoft.Web/sites",
                "westeurope",
                new Dictionary<string, string>()))];
            return Task.FromResult(new InventoryPage(resources, null, resources.Count));
        }
    }
}
