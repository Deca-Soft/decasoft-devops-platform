using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class InventoryEmptyStateTests
{
    private static readonly InventoryVisibilityDto Everything = new(InventoryScopeKind.All, SeesAnyEnvironment: true);

    [TestMethod]
    public void AnEmptyListWithNothingHiddenWaitsForTheNextScan()
    {
        var empty = InventoryViewModelMapper.DescribeEmpty(Everything, filtered: false, hiddenRows: 0);

        Assert.AreEqual(new InventoryEmptyState("No resources yet", "The list fills in after the next scan of your projects' resource groups.", OffersClear: false), empty);
    }

    [TestMethod]
    [DataRow(1, "There is 1 resource of a hidden type here. Tick Show hidden types to list it.")]
    [DataRow(3, "There are 3 resources of hidden types here. Tick Show hidden types to list them.")]
    public void AnEmptyListHidingRowsSaysSoInsteadOfWaitingForAScan(int hiddenRows, string text)
    {
        var empty = InventoryViewModelMapper.DescribeEmpty(Everything, filtered: false, hiddenRows);

        Assert.AreEqual(new InventoryEmptyState("Only hidden types here", text, OffersClear: false), empty);
    }

    [TestMethod]
    public void FiltersThatMatchOnlyHiddenRowsSayWhereTheyAreAndStillOfferToClear()
    {
        var empty = InventoryViewModelMapper.DescribeEmpty(Everything, filtered: true, hiddenRows: 2);

        Assert.AreEqual(
            new InventoryEmptyState("Only hidden types match these filters", "There are 2 resources of hidden types here. Tick Show hidden types to list them.", OffersClear: true),
            empty);
    }

    [TestMethod]
    public void AMemberInNoProjectIsStillToldWhy()
    {
        var empty = InventoryViewModelMapper.DescribeEmpty(new InventoryVisibilityDto(InventoryScopeKind.Member, SeesAnyEnvironment: false), filtered: false, hiddenRows: 0);

        Assert.AreEqual("You aren't in any project yet", empty.Title);
    }
}
