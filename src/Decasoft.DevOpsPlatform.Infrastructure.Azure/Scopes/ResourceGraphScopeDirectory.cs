using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Scopes;

/// <summary>
/// One Resource Graph query over <c>resourcecontainers</c>, across every subscription the host's read-only identity can read.
/// Subscriptions sort before groups, so once the groups pass their cap no later page can change either list.
/// </summary>
internal sealed class ResourceGraphScopeDirectory(IResourceGraphClient graph) : IAzureScopeDirectory
{
    /// <summary>At 1000 rows a page, room for both caps; a tenant with more subscriptions than that gets fewer groups, said as more.</summary>
    internal const int MaxPages = 3;

    private const string SubscriptionType = "microsoft.resources/subscriptions";
    private const string GroupType = "microsoft.resources/subscriptions/resourcegroups";

    // No limit or take: either would turn off the skip token (see InventoryQuery).
    internal const string Query = $"""
        resourcecontainers
        | where type =~ '{SubscriptionType}' or type =~ '{GroupType}'
        | extend sortName = tolower(name)
        | project id, name, type, subscriptionId, sortName
        | order by type asc, sortName asc, id asc
        """;

    public async Task<AzureScopeList> ListAsync(CancellationToken cancellationToken)
    {
        var subscriptions = new List<Row<AzureSubscription>>();
        var groups = new List<Row<AzureResourceGroup>>();
        string? skipToken = null;
        var pages = 0;
        do
        {
            var response = await graph.QueryAsync(Query, subscriptionId: null, skipToken, cancellationToken).ConfigureAwait(false);
            if (response.ResultTruncated && string.IsNullOrEmpty(response.SkipToken))
            {
                throw new InvalidOperationException("Resource Graph truncated the subscriptions and groups and returned no skip token.");
            }

            Read(response.Data, subscriptions, groups);
            skipToken = string.IsNullOrEmpty(response.SkipToken) ? null : response.SkipToken;
            pages++;
        }
        while (skipToken is not null && pages < MaxPages && groups.Count <= IAzureScopeDirectory.MaxResourceGroups);

        return new AzureScopeList(
            Ordered(subscriptions, IAzureScopeDirectory.MaxSubscriptions),
            Ordered(groups, IAzureScopeDirectory.MaxResourceGroups),
            MoreThanListed: skipToken is not null
                || subscriptions.Count > IAzureScopeDirectory.MaxSubscriptions
                || groups.Count > IAzureScopeDirectory.MaxResourceGroups);
    }

    private static void Read(BinaryData data, List<Row<AzureSubscription>> subscriptions, List<Row<AzureResourceGroup>> groups)
    {
        using var document = JsonDocument.Parse(data);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Resource Graph returned rows in an unexpected format.");
        }

        foreach (var row in document.RootElement.EnumerateArray())
        {
            var id = RequiredString(row, "id");
            var name = RequiredString(row, "name");
            var type = RequiredString(row, "type");
            if (!Guid.TryParse(RequiredString(row, "subscriptionId"), out var subscriptionId))
            {
                throw new InvalidOperationException("Resource Graph returned a row whose subscription isn't a GUID.");
            }

            if (string.Equals(type, SubscriptionType, StringComparison.OrdinalIgnoreCase))
            {
                subscriptions.Add(new(id, name, new AzureSubscription(subscriptionId, name)));
            }
            else if (string.Equals(type, GroupType, StringComparison.OrdinalIgnoreCase))
            {
                groups.Add(new(id, name, new AzureResourceGroup(subscriptionId, name)));
            }
            else
            {
                throw new InvalidOperationException("Resource Graph returned a row that is neither a subscription nor a resource group.");
            }
        }
    }

    private static List<T> Ordered<T>(List<Row<T>> rows, int max) =>
        [.. rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id, StringComparer.Ordinal).Take(max).Select(row => row.Value)];

    private static string RequiredString(JsonElement row, string property) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidOperationException($"Resource Graph row has no '{property}'.");

    private sealed record Row<T>(string Id, string Name, T Value);
}
