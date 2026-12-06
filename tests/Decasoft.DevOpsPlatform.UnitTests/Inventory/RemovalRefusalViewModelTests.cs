using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class RemovalRefusalViewModelTests
{
    private static readonly DateTimeOffset RefusedAt = new(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestMethod]
    public void ARefusedGroupOffersTheButtonOnlyToWhoMayApprove()
    {
        var refusal = Refusal(InventoryRemovalRefusalStatus.Refused);

        var forAdmin = refusal.ToViewModel(canApprove: true, RefusedAt);
        var forViewer = refusal.ToViewModel(canApprove: false, RefusedAt);

        Assert.IsTrue(forAdmin.CanApprove);
        Assert.IsFalse(forViewer.CanApprove);
        Assert.AreEqual("The last scan of rg-a would remove 6 of its 10 resources, which usually means lost read access. Nothing was deleted.", forViewer.Text);
        Assert.IsNull(forViewer.ApprovalText);
    }

    [TestMethod]
    public void AnApprovedRemovalSaysWhenItEndsAndOffersNoSecondApproval()
    {
        var approved = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt.AddHours(1));

        var model = approved.ToViewModel(canApprove: true, RefusedAt.AddHours(2));

        Assert.IsFalse(model.CanApprove);
        Assert.AreEqual(
            "An Admin approved this removal at Dec 6, 09:00 UTC. The next run deletes these 6 resources if it finds the same counts; the approval ends with that run or at Dec 7, 09:00 UTC.",
            model.ApprovalText);
    }

    [TestMethod]
    public void AnApprovalThatLapsedUnusedCanBeGivenAgain()
    {
        var approved = Refusal(InventoryRemovalRefusalStatus.Approved, approvedAt: RefusedAt);

        var model = approved.ToViewModel(canApprove: true, RefusedAt + InventoryRemovalRefusal.ApprovalLifetime);

        Assert.IsTrue(model.CanApprove);
        Assert.AreEqual("The approval given at Dec 6, 08:00 UTC expired unused.", model.ApprovalText);
    }

    [TestMethod]
    public void TheUnconfiguredGroupsRefusalSaysWhatWasRefused()
    {
        var refusal = new InventoryRemovalRefusalDto(3, 0, InventoryRemovalGuard.UnconfiguredGroups, null, null, 11, 10, InventoryRemovalRefusalStatus.Refused, RefusedAt, null, null);

        var model = refusal.ToViewModel(canApprove: false, RefusedAt);

        Assert.AreEqual(
            "Removing the resource groups no longer configured in Inventory:ResourceGroups was refused at Dec 6, 08:00 UTC: it would delete 10 of 11 resources, which looks like a configuration mistake. Nothing was deleted.",
            model.Text);
    }

    [TestMethod]
    public void AFailedLineFindsItsRefusalOnlyWhenTheScanWasRefusedForItsRemovals()
    {
        var models = new[] { Refusal(InventoryRemovalRefusalStatus.Refused).ToViewModel(canApprove: true, RefusedAt) };
        var refusedScan = Scan("RG-A", InventoryScan.RemovalImplausibleCode);

        Assert.AreEqual(1, InventoryRemovalRefusalMapper.ForScan(models, refusedScan)?.InventoryRemovalRefusalId, "Group names ignore case.");
        Assert.IsNull(InventoryRemovalRefusalMapper.ForScan(models, Scan("rg-a", InventoryScan.ScanErrorCode)), "A scan that failed for another reason has no removal to approve.");
        Assert.IsNull(InventoryRemovalRefusalMapper.ForScan(models, Scan("rg-b", InventoryScan.RemovalImplausibleCode)));
    }

    private static InventoryRemovalRefusalDto Refusal(InventoryRemovalRefusalStatus status, DateTimeOffset? approvedAt = null) =>
        new(1, 0, InventoryRemovalGuard.GroupScan, Subscription, "rg-a", 10, 6, status, RefusedAt, approvedAt, approvedAt + InventoryRemovalRefusal.ApprovalLifetime);

    private static InventoryScanDto Scan(string group, string failureCode) =>
        new(Subscription, group, InventoryScanStatus.Failed, RefusedAt, RefusedAt, 4, 0, failureCode, InventoryScanKind.Scan);
}
