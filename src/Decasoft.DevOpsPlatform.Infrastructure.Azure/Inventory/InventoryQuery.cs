using Decasoft.DevOpsPlatform.Application.Azure;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

/// <summary>
/// The Resource Graph query for one resource group. Ordered by a unique column so paging is stable,
/// and without <c>limit</c>/<c>take</c>, which would turn off the skip token
/// (https://learn.microsoft.com/azure/governance/resource-graph/concepts/work-with-data#paging-results).
/// The group name is safe to embed: <see cref="ResourceGroupScope"/> only allows Azure's name characters.
/// </summary>
internal static class InventoryQuery
{
    public static string ForResourceGroup(ResourceGroupScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        return $"""
            Resources
            | where resourceGroup =~ '{scope.ResourceGroupName}'
            | project id, name, type, location, tags
            | order by id asc
            """;
    }
}
