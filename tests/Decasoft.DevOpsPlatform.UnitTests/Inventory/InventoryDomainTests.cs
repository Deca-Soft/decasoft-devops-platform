using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
    private static readonly Guid Subscription = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestMethod]
    public void TheResourceIdHashIgnoresCaseBecauseAzureIdsAreCaseInsensitive()
    {
        var lower = InventoryItem.HashResourceId("/subscriptions/s/resourcegroups/rg/providers/microsoft.web/sites/app");
        var mixed = InventoryItem.HashResourceId("/subscriptions/S/resourceGroups/RG/providers/Microsoft.Web/sites/App");

        Assert.IsTrue(lower.AsSpan().SequenceEqual(mixed));
        Assert.HasCount(InventoryItem.ResourceIdHashLength, lower);
    }

    [TestMethod]
    public void RefreshRecordsTheScanAndWhatAzureReportsNow()
    {
        var item = Item("app", scanId: 1);

        item.Refresh("app-renamed", "Microsoft.Web/sites", "westeurope", """{"env":"test"}""", scanId: 2, Now.AddHours(1));

        Assert.AreEqual("app-renamed", item.Name);
        Assert.AreEqual(2, item.LastScanId);
        Assert.AreEqual(Now, item.FirstSeenAtUtc, "First seen never moves.");
        Assert.AreEqual(Now.AddHours(1), item.LastSeenAtUtc);
    }

    [TestMethod]
    public void ARejectedRefreshChangesNothing()
    {
        var item = Item("app", scanId: 1);

        // The name is fine, the location is too long: nothing may be half-applied.
        Assert.ThrowsExactly<DomainException>(() =>
            item.Refresh("app-renamed", "Microsoft.Web/sites", new string('l', InventoryItem.LocationMaxLength + 1), "{}", scanId: 2, Now));

        Assert.AreEqual("app", item.Name);
        Assert.AreEqual("westeurope", item.Location);
        Assert.AreEqual(1, item.LastScanId);
    }

    [TestMethod]
    public void AnOlderOverlappingScanNeverMovesTheLastScanBack()
    {
        // Scan 6 already saw the row; scan 5, still running, must not take it back, or 6's completion deletes it.
        var refreshed = Item("app", scanId: 6);
        var marked = Item("app", scanId: 6);

        refreshed.Refresh("app-old-name", "Microsoft.Web/sites", "northeurope", """{"env":"old"}""", scanId: 5, Now.AddMinutes(1));
        marked.MarkSeen(scanId: 5, Now.AddMinutes(1));

        Assert.AreEqual(6, refreshed.LastScanId);
        Assert.AreEqual("app", refreshed.Name, "The newer scan's name wins.");
        Assert.AreEqual("westeurope", refreshed.Location, "The newer scan's location wins.");
        Assert.AreEqual("{}", refreshed.TagsJson, "The newer scan's tags win.");
        Assert.AreEqual(Now, refreshed.LastSeenAtUtc, "The older scan doesn't move the sighting.");
        Assert.AreEqual(6, marked.LastScanId);
        Assert.AreEqual(Now, marked.LastSeenAtUtc, "The older scan doesn't move the sighting.");
    }

    [TestMethod]
    public void AnItemIsAlwaysWrittenByAScan()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => Item("app", scanId: 0));
        Assert.AreEqual("inventory.scan_required", error.Code);
    }

    [TestMethod]
    public void ANameLongerThanTheColumnIsRejected()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => Item(new string('a', InventoryItem.NameMaxLength + 1), scanId: 1));
        Assert.AreEqual("inventory.field_invalid", error.Code);
    }

    [TestMethod]
    public void AScanFinishesOnlyOnce()
    {
        var scan = InventoryScan.Start(Subscription, "rg", Now);
        scan.Complete(itemsSeen: 10, itemsRemoved: 2, Now.AddMinutes(1));

        Assert.AreEqual(InventoryScanStatus.Completed, scan.Status);
        var error = Assert.ThrowsExactly<DomainException>(() => scan.Fail(10, InventoryScan.ScanErrorCode, Now.AddMinutes(2)));
        Assert.AreEqual("inventory.scan_finished", error.Code);
        Assert.IsNull(scan.FailureCode);
    }

    [TestMethod]
    public void AFailedScanKeepsWhyItFailed()
    {
        var scan = InventoryScan.Start(Subscription, "rg", Now);

        scan.Fail(3, InventoryScan.RemovalImplausibleCode, Now.AddMinutes(1));

        Assert.AreEqual(InventoryScanStatus.Failed, scan.Status);
        Assert.AreEqual(InventoryScan.RemovalImplausibleCode, scan.FailureCode);
    }

    [TestMethod]
    public void AFailureCodeLongerThanTheColumnIsRejectedAndTheScanKeepsRunning()
    {
        var scan = InventoryScan.Start(Subscription, "rg", Now);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => scan.Fail(0, new string('c', InventoryScan.FailureCodeMaxLength + 1), Now));

        Assert.AreEqual(InventoryScanStatus.Running, scan.Status);
        Assert.IsNull(scan.FailureCode);
    }

    [TestMethod]
    public void AScanNeedsASubscription()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => InventoryScan.Start(Guid.Empty, "rg", Now));
        Assert.AreEqual("inventory.scope_invalid", error.Code);
    }

    [TestMethod]
    [DataRow(null, PageRequest<InventoryItemSort>.DefaultCount)]
    [DataRow(0, 1)]
    [DataRow(30, 30)]
    [DataRow(100_000, PageRequest<InventoryItemSort>.MaxCount)]
    public void APageIsAlwaysLimited(int? asked, int applied)
    {
        var page = new PageRequest<InventoryItemSort>(-5, asked, InventoryItemSort.Name, Descending: false);

        Assert.AreEqual(applied, page.EffectiveCount);
        Assert.AreEqual(0, page.EffectiveStartIndex);
    }

    private static InventoryItem Item(string name, int scanId) => InventoryItem.Create(
        $"/subscriptions/{Subscription}/resourceGroups/rg/providers/Microsoft.Web/sites/{name}",
        Subscription, "rg", name, "Microsoft.Web/sites", "westeurope", "{}", scanId, Now);
}
