using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.UnitTests.Inventory;

[TestClass]
public sealed class ResourceTypesTests
{
    // The 27 types of the local inventory on 2026-12-07, lower case as Resource Graph returned them.
    [TestMethod]
    [DataRow("microsoft.alertsmanagement/smartdetectoralertrules", "Smart detector alert rule", ResourceTypeCategory.Monitoring, true)]
    [DataRow("microsoft.app/containerapps", "Container app", ResourceTypeCategory.Containers, false)]
    [DataRow("microsoft.app/jobs", "Container apps job", ResourceTypeCategory.Containers, false)]
    [DataRow("microsoft.app/managedenvironments", "Container apps environment", ResourceTypeCategory.Containers, false)]
    [DataRow("microsoft.automation/automationaccounts", "Automation account", ResourceTypeCategory.Other, false)]
    [DataRow("microsoft.automation/automationaccounts/runbooks", "Runbook", ResourceTypeCategory.Other, true)]
    [DataRow("microsoft.cognitiveservices/accounts", "AI services account", ResourceTypeCategory.AI, false)]
    [DataRow("microsoft.communication/communicationservices", "Communication Services resource", ResourceTypeCategory.Integration, false)]
    [DataRow("microsoft.communication/emailservices", "Email Communication Services resource", ResourceTypeCategory.Integration, false)]
    [DataRow("microsoft.communication/emailservices/domains", "Email Communication Services domain", ResourceTypeCategory.Integration, true)]
    [DataRow("microsoft.containerregistry/registries", "Container registry", ResourceTypeCategory.Containers, false)]
    [DataRow("microsoft.eventgrid/systemtopics", "Event Grid system topic", ResourceTypeCategory.Integration, false)]
    [DataRow("microsoft.insights/actiongroups", "Action group", ResourceTypeCategory.Monitoring, true)]
    [DataRow("microsoft.insights/components", "Application Insights", ResourceTypeCategory.Monitoring, false)]
    [DataRow("microsoft.insights/metricalerts", "Metric alert rule", ResourceTypeCategory.Monitoring, true)]
    [DataRow("microsoft.insights/scheduledqueryrules", "Log search alert rule", ResourceTypeCategory.Monitoring, true)]
    [DataRow("microsoft.keyvault/vaults", "Key vault", ResourceTypeCategory.Security, false)]
    [DataRow("microsoft.machinelearningservices/workspaces", "Azure Machine Learning workspace", ResourceTypeCategory.AI, false)]
    [DataRow("microsoft.managedidentity/userassignedidentities", "Managed identity", ResourceTypeCategory.Security, false)]
    [DataRow("microsoft.operationalinsights/workspaces", "Log Analytics workspace", ResourceTypeCategory.Monitoring, false)]
    [DataRow("microsoft.search/searchservices", "AI Search service", ResourceTypeCategory.AI, false)]
    [DataRow("microsoft.signalrservice/webpubsub", "Web PubSub service", ResourceTypeCategory.Integration, false)]
    [DataRow("microsoft.sql/servers", "SQL server", ResourceTypeCategory.Data, false)]
    [DataRow("microsoft.sql/servers/databases", "SQL database", ResourceTypeCategory.Data, false)]
    [DataRow("microsoft.storage/storageaccounts", "Storage account", ResourceTypeCategory.Storage, false)]
    [DataRow("microsoft.web/serverfarms", "App Service plan", ResourceTypeCategory.Compute, false)]
    [DataRow("microsoft.web/sites", "Web or function app", ResourceTypeCategory.Compute, false)]
    public void EveryTypeOfTheLocalInventoryHasAFriendlyNameAndACategory(string type, string friendlyName, ResourceTypeCategory category, bool hidden)
    {
        var info = ResourceTypes.Of(type);

        Assert.AreEqual(new ResourceTypeInfo(friendlyName, category, hidden), info);
    }

    [TestMethod]
    [DataRow("Microsoft.Sql/servers/databases")]
    [DataRow("MICROSOFT.SQL/SERVERS/DATABASES")]
    public void ADatabaseStaysVisibleWhateverCaseAzureReturns(string type)
    {
        var info = ResourceTypes.Of(type);

        Assert.IsFalse(info.Hidden);
        Assert.AreEqual("SQL database", info.FriendlyName);
    }

    [TestMethod]
    [DataRow("Microsoft.AlertsManagement/smartDetectorAlertRules")]
    [DataRow("Microsoft.AlertsManagement/actionRules")]
    [DataRow("Microsoft.Insights/metricAlerts")]
    [DataRow("Microsoft.Insights/scheduledQueryRules")]
    [DataRow("Microsoft.Insights/activityLogAlerts")]
    [DataRow("Microsoft.Insights/actionGroups")]
    [DataRow("Microsoft.Insights/components/ProactiveDetectionConfigs")]
    [DataRow("Microsoft.Automation/automationAccounts/runbooks")]
    [DataRow("Microsoft.Communication/emailServices/domains")]
    [DataRow("Microsoft.Network/privateDnsZones/virtualNetworkLinks")]
    public void SupportingTypesAreHiddenWhateverCaseAzureReturns(string type)
    {
        Assert.IsTrue(ResourceTypes.Of(type).Hidden);
        Assert.IsTrue(ResourceTypes.Of(type.ToUpperInvariant()).Hidden);
        Assert.Contains(type, ResourceTypes.HiddenTypes, StringComparer.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void TheHiddenListIsExactlyTheCatalogsHiddenTypesInLowerCaseOnce()
    {
        var hidden = ResourceTypes.HiddenTypes;

        Assert.IsNotEmpty(hidden);
        Assert.IsTrue(hidden.All(type => ResourceTypes.Of(type).Hidden), "A listed type the catalog doesn't hide would vanish from the grid only.");
        CollectionAssert.AreEqual(hidden.Select(type => type.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray(), hidden.ToArray());
        Assert.HasCount(hidden.Count, hidden.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    [TestMethod]
    [DataRow("Contoso.Widgets/gadgets", "Gadgets (contoso.widgets)")]
    [DataRow("microsoft.newservice/somethings", "Somethings (microsoft.newservice)")]
    [DataRow("Microsoft.NewService/someThings", "Some things (microsoft.newservice)")]
    [DataRow("Microsoft.NewService/parents/childThings", "Child things (microsoft.newservice/parents)")]
    [DataRow("microsoft.compute/virtualmachines/extensions", "Extensions (microsoft.compute/virtualmachines)")]
    [DataRow("microsoft.hybridcompute/machines/extensions", "Extensions (microsoft.hybridcompute/machines)")]
    [DataRow("Microsoft.Compute/galleries/images", "Images (microsoft.compute/galleries)")]
    [DataRow("Microsoft.Compute/images", "Images (microsoft.compute)")]
    public void AnUnknownTypeIsNamedAfterItsLastSegmentAndWhatComesBeforeItInOtherAndVisible(string type, string friendlyName)
    {
        var info = ResourceTypes.Of(type);

        Assert.AreEqual(new ResourceTypeInfo(friendlyName, ResourceTypeCategory.Other, Hidden: false), info);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Microsoft.")]
    [DataRow("Microsoft.Web/")]
    public void ATypeWithNoLastSegmentKeepsItsRawText(string type)
    {
        var info = ResourceTypes.Of(type);

        Assert.AreEqual(new ResourceTypeInfo(type, ResourceTypeCategory.Other, Hidden: false), info);
    }
}
