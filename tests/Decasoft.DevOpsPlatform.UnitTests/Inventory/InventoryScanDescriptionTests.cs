using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryScanDescriptionTests
{
    private static readonly DateTimeOffset Started = new(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ARefusedRemovalSaysWhyAndThatNothingWasDeleted()
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed(InventoryScan.RemovalImplausibleCode), isConfigured: true);

        Assert.AreEqual(
            "The last scan of rg-test stopped at Dec 5, 08:01 UTC: it would have removed most or all of the group's resources, which usually means lost read access. Nothing was deleted.",
            line);
    }

    [TestMethod]
    [DataRow(InventoryScan.ScanErrorCode)]
    [DataRow("inventory.scan_not_found")]
    [DataRow(null)]
    public void AnyOtherFailureGetsTheGenericLine(string? failureCode)
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed(failureCode), isConfigured: true);

        Assert.AreEqual("The last scan of rg-test failed at Dec 5, 08:01 UTC; the list shows the previous data.", line);
    }

    [TestMethod]
    public void TheCodeItselfIsNeverShown()
    {
        var line = InventoryViewModelMapper.DescribeScan(Failed("inventory.something_new"), isConfigured: true);

        Assert.DoesNotContain("inventory.", line);
    }

    private static InventoryScanDto Failed(string? failureCode) =>
        new("rg-test", InventoryScanStatus.Failed, Started, Started.AddMinutes(1), ItemsSeen: 0, ItemsRemoved: 0, failureCode, InventoryScanKind.Scan);
}
