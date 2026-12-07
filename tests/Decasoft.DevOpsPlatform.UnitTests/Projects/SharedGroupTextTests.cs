using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Projects;

namespace Decasoft.DevOpsPlatform.UnitTests.Projects;

[TestClass]
public sealed class SharedGroupTextTests
{
    [TestMethod]
    [DataRow("billing", false, "Used by billing")]
    [DataRow("billing;payments", false, "Used by billing and payments")]
    [DataRow("a;b;c", false, "Used by a, b and c")]
    [DataRow("a;b;c;d;e", true, "Used by a, b, c, d, e and others")]
    public void AnInventoryRowNamesTheProjectsThatShareItsGroup(string names, bool more, string expected) =>
        Assert.AreEqual(expected, SharedGroupText.ForInventory(new SharedGroupDto(names.Split(';'), more)));

    [TestMethod]
    public void AGroupSharedWithoutNamesNamesNoProject()
    {
        Assert.AreEqual("Also used by other projects", SharedGroupText.ForInventory(SharedGroupDto.Unnamed));
        Assert.AreEqual("Also used by other projects", SharedGroupText.ForEnvironment(SharedGroupDto.Unnamed));
    }

    [TestMethod]
    public void AProjectNamesEachOtherProjectOnceAndCutsTheListAtFive()
    {
        SharedGroupDto[] sharings = [new(["billing", "audit"], false), new(["billing"], false)];
        SharedGroupDto[] many = [new(["a", "b", "c"], false), new(["d", "e", "f"], false)];

        Assert.AreEqual("Shares resource groups with audit and billing", SharedGroupText.ForProject(sharings));
        Assert.AreEqual("Shares resource groups with a, b, c, d, e and others", SharedGroupText.ForProject(many));
    }
}
