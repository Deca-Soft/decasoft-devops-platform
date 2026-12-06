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
    public void TheTypeFilterOffersEachKnownTypeByItsFriendlyNameWithTheRawTypeAsItsValue()
    {
        var options = ResourceTypeLooks.FilterOptions;

        CollectionAssert.AreEqual(
            new[]
            {
                new ResourceTypeOption("Microsoft.Web/serverFarms", "App Service plan"),
                new ResourceTypeOption("Microsoft.EventGrid/systemTopics", "Event Grid system topic"),
                new ResourceTypeOption("Microsoft.KeyVault/vaults", "Key vault"),
                new ResourceTypeOption("Microsoft.Storage/storageAccounts", "Storage account"),
                new ResourceTypeOption("Microsoft.Web/sites", "Web or function app"),
            },
            options.ToArray());
    }
}
