using System.Text;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <summary>The Type filter shows its headings in this order.</summary>
public enum ResourceTypeCategory
{
    Compute,
    Containers,
    Data,
    Storage,
    AI,
    Integration,
    Monitoring,
    Security,
    Networking,
    Other,
}

/// <param name="Hidden">Left out of the grid, the counts and the Type filter unless the user shows hidden types.</param>
public sealed record ResourceTypeInfo(string FriendlyName, ResourceTypeCategory Category, bool Hidden);

/// <summary>
/// The resource types the inventory names. Names follow Learn's resource table where it lists the type
/// (https://learn.microsoft.com/azure/cloud-adoption-framework/ready/azure-best-practices/resource-abbreviations).
/// Azure publishes no list of the types the portal hides: the hidden flags are ours (docs/17 "Grids and large reads").
/// </summary>
public static class ResourceTypes
{
    // Azure resource types ignore case, and Resource Graph returns them lower case while ARM returns them in camel case.
    private static readonly Dictionary<string, ResourceTypeInfo> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.Web/sites"] = new("Web or function app", ResourceTypeCategory.Compute, false),
        ["Microsoft.Web/sites/slots"] = new("Deployment slot", ResourceTypeCategory.Compute, false),
        ["Microsoft.Web/serverFarms"] = new("App Service plan", ResourceTypeCategory.Compute, false),
        ["Microsoft.Web/staticSites"] = new("Static web app", ResourceTypeCategory.Compute, false),
        ["Microsoft.Compute/virtualMachines"] = new("Virtual machine", ResourceTypeCategory.Compute, false),
        ["Microsoft.Compute/virtualMachineScaleSets"] = new("Virtual machine scale set", ResourceTypeCategory.Compute, false),
        ["Microsoft.Compute/disks"] = new("Managed disk", ResourceTypeCategory.Compute, false),

        ["Microsoft.App/containerApps"] = new("Container app", ResourceTypeCategory.Containers, false),
        ["Microsoft.App/jobs"] = new("Container apps job", ResourceTypeCategory.Containers, false),
        ["Microsoft.App/managedEnvironments"] = new("Container apps environment", ResourceTypeCategory.Containers, false),
        ["Microsoft.ContainerRegistry/registries"] = new("Container registry", ResourceTypeCategory.Containers, false),
        ["Microsoft.ContainerInstance/containerGroups"] = new("Container instance", ResourceTypeCategory.Containers, false),
        ["Microsoft.ContainerService/managedClusters"] = new("AKS cluster", ResourceTypeCategory.Containers, false),

        ["Microsoft.Sql/servers"] = new("SQL server", ResourceTypeCategory.Data, false),
        ["Microsoft.Sql/servers/databases"] = new("SQL database", ResourceTypeCategory.Data, false),
        ["Microsoft.DocumentDB/databaseAccounts"] = new("Azure Cosmos DB account", ResourceTypeCategory.Data, false),
        ["Microsoft.DBforPostgreSQL/flexibleServers"] = new("PostgreSQL flexible server", ResourceTypeCategory.Data, false),

        ["Microsoft.Storage/storageAccounts"] = new("Storage account", ResourceTypeCategory.Storage, false),

        ["Microsoft.CognitiveServices/accounts"] = new("AI services account", ResourceTypeCategory.AI, false),
        ["Microsoft.MachineLearningServices/workspaces"] = new("Azure Machine Learning workspace", ResourceTypeCategory.AI, false),
        ["Microsoft.Search/searchServices"] = new("AI Search service", ResourceTypeCategory.AI, false),

        ["Microsoft.Communication/communicationServices"] = new("Communication Services resource", ResourceTypeCategory.Integration, false),
        ["Microsoft.Communication/emailServices"] = new("Email Communication Services resource", ResourceTypeCategory.Integration, false),
        ["Microsoft.Communication/emailServices/domains"] = new("Email Communication Services domain", ResourceTypeCategory.Integration, true),
        ["Microsoft.EventGrid/systemTopics"] = new("Event Grid system topic", ResourceTypeCategory.Integration, false),
        ["Microsoft.EventHub/namespaces"] = new("Event Hubs namespace", ResourceTypeCategory.Integration, false),
        ["Microsoft.ServiceBus/namespaces"] = new("Service Bus namespace", ResourceTypeCategory.Integration, false),
        ["Microsoft.Logic/workflows"] = new("Logic app", ResourceTypeCategory.Integration, false),
        ["Microsoft.ApiManagement/service"] = new("API Management service", ResourceTypeCategory.Integration, false),
        ["Microsoft.SignalRService/webPubSub"] = new("Web PubSub service", ResourceTypeCategory.Integration, false),

        ["Microsoft.Insights/components"] = new("Application Insights", ResourceTypeCategory.Monitoring, false),
        ["Microsoft.Insights/components/ProactiveDetectionConfigs"] = new("Application Insights smart detection rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.Insights/actionGroups"] = new("Action group", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.Insights/metricAlerts"] = new("Metric alert rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.Insights/scheduledQueryRules"] = new("Log search alert rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.Insights/activityLogAlerts"] = new("Activity log alert rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.AlertsManagement/smartDetectorAlertRules"] = new("Smart detector alert rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.AlertsManagement/actionRules"] = new("Alert processing rule", ResourceTypeCategory.Monitoring, true),
        ["Microsoft.OperationalInsights/workspaces"] = new("Log Analytics workspace", ResourceTypeCategory.Monitoring, false),

        ["Microsoft.KeyVault/vaults"] = new("Key vault", ResourceTypeCategory.Security, false),
        ["Microsoft.ManagedIdentity/userAssignedIdentities"] = new("Managed identity", ResourceTypeCategory.Security, false),

        ["Microsoft.Network/virtualNetworks"] = new("Virtual network", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/networkInterfaces"] = new("Network interface", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/networkSecurityGroups"] = new("Network security group", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/publicIPAddresses"] = new("Public IP address", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/privateEndpoints"] = new("Private endpoint", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/privateDnsZones"] = new("Private DNS zone", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/privateDnsZones/virtualNetworkLinks"] = new("Private DNS zone link", ResourceTypeCategory.Networking, true),
        ["Microsoft.Network/applicationGateways"] = new("Application gateway", ResourceTypeCategory.Networking, false),
        ["Microsoft.Network/loadBalancers"] = new("Load balancer", ResourceTypeCategory.Networking, false),

        ["Microsoft.Automation/automationAccounts"] = new("Automation account", ResourceTypeCategory.Other, false),
        ["Microsoft.Automation/automationAccounts/runbooks"] = new("Runbook", ResourceTypeCategory.Other, true),
        ["Microsoft.AppConfiguration/configurationStores"] = new("App Configuration store", ResourceTypeCategory.Other, false),
    };

    /// <summary>The hidden types, lower case, in ordinal order: the list the database queries leave out.</summary>
    public static IReadOnlyList<string> HiddenTypes { get; } =
        [.. Known.Where(entry => entry.Value.Hidden).Select(entry => entry.Key.ToLowerInvariant()).Order(StringComparer.Ordinal)];

    /// <summary>A type the catalog doesn't know is named after its last segment, in <see cref="ResourceTypeCategory.Other"/>, and never hidden.</summary>
    public static ResourceTypeInfo Of(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Known.TryGetValue(type, out var info) ? info : new(NameOfLastSegment(type), ResourceTypeCategory.Other, Hidden: false);
    }

    // "someThings" reads "Some things"; Resource Graph's lower-case "somethings" can only read "Somethings".
    private static string NameOfLastSegment(string type)
    {
        var segment = type[(type.LastIndexOf('/') + 1)..];
        if (segment.Length == 0 || segment.Length == type.Length)
        {
            return type;
        }

        var name = new StringBuilder(segment.Length + 4);
        for (var i = 0; i < segment.Length; i++)
        {
            var letter = segment[i];
            if (i > 0 && char.IsUpper(letter) && !char.IsUpper(segment[i - 1]))
            {
                name.Append(' ');
            }

            name.Append(i == 0 ? char.ToUpperInvariant(letter) : char.ToLowerInvariant(letter));
        }

        return name.ToString();
    }
}
