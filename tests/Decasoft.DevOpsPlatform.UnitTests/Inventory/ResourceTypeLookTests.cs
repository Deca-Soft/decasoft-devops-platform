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
    [DataRow("Microsoft.Sql/servers", "S", ResourceTypeTone.Other, "SQL server")]
    [DataRow("microsoft.insights/components", "I", ResourceTypeTone.Other, "Application Insights")]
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
    [DataRow("Contoso.Widgets/gadgets", "C", "Gadgets (contoso.widgets)")]
    [DataRow("Microsoft.NewService/someThings", "N", "Some things (microsoft.newservice)")]
    public void AnUnknownTypeIsNamedAfterItsLastSegmentAndWhatComesBeforeItAndTakesItsProvidersFirstLetter(string type, string letter, string friendlyName)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual(new ResourceTypeLook(letter, ResourceTypeTone.Other, friendlyName), look);
    }

    [TestMethod]
    [DataRow("", "")]
    [DataRow("Microsoft.", "Microsoft.")]
    [DataRow("/sites", "Sites")]
    public void ATypeWithNoProviderLetterGetsAQuestionMark(string type, string friendlyName)
    {
        var look = ResourceTypeLooks.Of(type);

        Assert.AreEqual("?", look.Letter);
        Assert.AreEqual(friendlyName, look.FriendlyName);
    }

    [TestMethod]
    public void TheTypeFilterGroupsFriendlyNamesUnderTheirCategoryInCatalogOrderSortedByNameWithTheRawTypeAsTheValue()
    {
        var groups = ResourceTypeLooks.FilterOptionsFor(
            ["Microsoft.Web/sites", "microsoft.insights/components", "Contoso.Widgets/gadgets", "microsoft.keyvault/vaults",
             "Microsoft.Web/serverFarms", "microsoft.operationalinsights/workspaces"]);

        Assert.AreEqual(
            "Compute: Microsoft.Web/serverFarms=App Service plan, Microsoft.Web/sites=Web or function app"
            + " | Monitoring: microsoft.insights/components=Application Insights, microsoft.operationalinsights/workspaces=Log Analytics workspace"
            + " | Security: microsoft.keyvault/vaults=Key vault"
            + " | Other: Contoso.Widgets/gadgets=Gadgets (contoso.widgets)",
            Describe(groups));
    }

    [TestMethod]
    public void TypesSharingALastSegmentAreToldApartByWhatComesBeforeIt()
    {
        var groups = ResourceTypeLooks.FilterOptionsFor(["Contoso.Widgets/gadgets", "Contoso.Widgets/parents/gadgets", "Fabrikam.Tools/gadgets"]);

        Assert.AreEqual(
            "Other: Contoso.Widgets/gadgets=Gadgets (contoso.widgets), Contoso.Widgets/parents/gadgets=Gadgets (contoso.widgets/parents), Fabrikam.Tools/gadgets=Gadgets (fabrikam.tools)",
            Describe(groups));
    }

    [TestMethod]
    public void AnEmptyInventoryOffersNoType()
    {
        Assert.IsEmpty(ResourceTypeLooks.FilterOptionsFor([]));
    }

    private static string Describe(IReadOnlyList<ResourceTypeOptionGroup> groups) =>
        string.Join(" | ", groups.Select(group => $"{group.Label}: {string.Join(", ", group.Options.Select(option => $"{option.Type}={option.Text}"))}"));
}
