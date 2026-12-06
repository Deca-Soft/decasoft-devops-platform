using Decasoft.DevOpsPlatform.Web.UI.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class ResourceTypeLookTests
{
    [TestMethod]
    [DataRow("Microsoft.Web/sites", "W", ResourceTypeTone.Web, "Web or function app")]
    [DataRow("Microsoft.Web/serverFarms", "P", ResourceTypeTone.Plan, "App Service plan")]
    [DataRow("Microsoft.KeyVault/vaults", "K", ResourceTypeTone.KeyVault, "Key vault")]
    [DataRow("Microsoft.Storage/storageAccounts", "S", ResourceTypeTone.Storage, "Storage account")]
    [DataRow("Microsoft.EventGrid/systemTopics", "E", ResourceTypeTone.Other, "Event Grid system topic")]
    public void AKnownTypeGetsItsChipAndFriendlyName(string type, string letter, ResourceTypeTone tone, string friendlyName)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual(new ResourceTypeLook(letter, tone, friendlyName), look);
    }

    [TestMethod]
    [DataRow("microsoft.web/serverfarms")]
    [DataRow("MICROSOFT.WEB/SERVERFARMS")]
    public void TheTypeMatchesWhateverCaseAzureReturns(string type)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual("App Service plan", look.FriendlyName);
    }

    [TestMethod]
    [DataRow("Microsoft.Sql/servers", "S")]
    [DataRow("microsoft.insights/components", "I")]
    [DataRow("Contoso.Widgets/gadgets", "C")]
    public void AnUnknownTypeKeepsItsRawNameAndTakesItsProvidersFirstLetter(string type, string letter)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual(new ResourceTypeLook(letter, ResourceTypeTone.Other, type), look);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Microsoft.")]
    [DataRow("/sites")]
    public void ATypeWithNoProviderLetterGetsAQuestionMark(string type)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual("?", look.Letter);
        Assert.AreEqual(type, look.FriendlyName);
    }

    [TestMethod]
    public void TheTypeFilterOffersTheInventorysTypesByTextWithTheRawTypeAsTheValue()
    {
        var options = ResourceTypeLooks.FilterOptionsFor(
            ["Microsoft.Web/sites", "Microsoft.Sql/servers", "microsoft.keyvault/vaults", "Microsoft.Web/serverFarms"]);

        CollectionAssert.AreEqual(
            new[]
            {
                new ResourceTypeOption("Microsoft.Web/serverFarms", "App Service plan"),
                new ResourceTypeOption("microsoft.keyvault/vaults", "Key vault"),
                new ResourceTypeOption("Microsoft.Sql/servers", "Microsoft.Sql/servers"),
                new ResourceTypeOption("Microsoft.Web/sites", "Web or function app"),
            },
            options.ToArray());
    }

    [TestMethod]
    public void AnEmptyInventoryOffersNoType()
    {
        Assert.IsEmpty(ResourceTypeLooks.FilterOptionsFor([]));
    }
}
