using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

// The key is what SQL and C# both match groups by, so it may only use a rule both compute identically (DOP-76 round 2).
[TestClass]
public sealed class ResourceGroupNamesTests
{
    [TestMethod]
    [DataRow("rg-payments", "RG-PAYMENTS")]
    [DataRow("Rg-Payments_01.(x)", "RG-PAYMENTS_01.(X)")]
    [DataRow("rg-ı", "RG-ı")]
    [DataRow("rg-İ", "RG-İ")]
    [DataRow("rg-ß", "RG-ß")]
    [DataRow("rg-ä", "RG-ä")]
    [DataRow("rg-ა", "RG-ა")]
    [DataRow("ｒｇ-ａ", "ｒｇ-ａ")]
    public void OnlyAsciiLettersAreUpperCased(string name, string key) =>
        Assert.AreEqual(key, ResourceGroupNames.KeyOf(name));

    [TestMethod]
    [DataRow("rg-i", "rg-ı")]
    [DataRow("rg-i", "rg-İ")]
    [DataRow("rg-ss", "rg-ß")]
    [DataRow("rg-a", "ｒｇ-ａ")]
    public void ALookAlikeIsAnotherGroup(string name, string lookAlike) =>
        Assert.IsFalse(ResourceGroupNames.Same(name, lookAlike));

    [TestMethod]
    [DataRow("rg-a", "RG-A")]
    [DataRow("Rg-Payments", "rG-pAYMENTS")]
    public void AsciiCaseAloneNeverMakesAnotherGroup(string name, string other)
    {
        Assert.IsTrue(ResourceGroupNames.Same(name, other));
        Assert.AreEqual(ResourceGroupNames.Comparer.GetHashCode(name), ResourceGroupNames.Comparer.GetHashCode(other));
    }

    [TestMethod]
    public void ANonAsciiCaseVariantIsAnotherGroupSoAtWorstItReadsAsUnmapped() =>
        Assert.IsFalse(ResourceGroupNames.Same("rg-Ä", "rg-ä"));
}
