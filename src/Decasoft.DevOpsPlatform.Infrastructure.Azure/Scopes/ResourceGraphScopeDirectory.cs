using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;
using global::Azure;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Scopes;

/// <summary>
/// One Resource Graph query over <c>resourcecontainers</c>, across every subscription the host's read-only identity can read.
/// Subscriptions sort before groups, so once the groups pass their cap no later page can change either list.
/// </summary>
internal sealed class ResourceGraphScopeDirectory(IResourceGraphClient graph) : IAzureScopeDirectory
{
    /// <summary>At 1000 rows a page, room for both caps; with 3000 or more subscriptions no group is reached, said as more.</summary>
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
        // Azure resource IDs ignore case; skip-token paging is not a snapshot, so a row can come back on a later page.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? skipToken = null;
        var pages = 0;
        do
        {
            var response = await QueryAsync(skipToken, cancellationToken).ConfigureAwait(false);
            if (response.ResultTruncated && string.IsNullOrEmpty(response.SkipToken))
            {
                throw new AzureScopeDirectoryException(AzureScopeFailure.Truncated);
            }

            Read(response.Data, seen, subscriptions, groups);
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

    private async Task<ResourceGraphResponse> QueryAsync(string? skipToken, CancellationToken cancellationToken)
    {
        try
        {
            return await graph.QueryAsync(Query, subscriptionId: null, skipToken, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException exception) when (exception.Status == 0)
        {
            throw new AzureScopeDirectoryException(AzureScopeFailure.NoAnswer, innerException: exception);
        }
        catch (RequestFailedException exception)
        {
            throw new AzureScopeDirectoryException(AzureScopeFailure.ErrorStatus, exception.Status, exception);
        }
    }

    private static void Read(BinaryData data, HashSet<string> seen, List<Row<AzureSubscription>> subscriptions, List<Row<AzureResourceGroup>> groups)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException exception)
        {
            throw new AzureScopeDirectoryException(AzureScopeFailure.UnreadableAnswer, innerException: exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new AzureScopeDirectoryException(AzureScopeFailure.UnreadableAnswer);
            }

            foreach (var row in document.RootElement.EnumerateArray())
            {
                var id = RequiredString(row, "id");
                var name = RequiredString(row, "name");
                var type = RequiredString(row, "type");
                if (!Guid.TryParse(RequiredString(row, "subscriptionId"), out var subscriptionId))
                {
                    throw new AzureScopeDirectoryException(AzureScopeFailure.UnreadableAnswer);
                }

                var isSubscription = string.Equals(type, SubscriptionType, StringComparison.OrdinalIgnoreCase);
                if (!isSubscription && !string.Equals(type, GroupType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new AzureScopeDirectoryException(AzureScopeFailure.UnreadableAnswer);
                }

                if (!seen.Add(id))
                {
                    continue;
                }

                if (isSubscription)
                {
                    subscriptions.Add(new(id, name, new AzureSubscription(subscriptionId, name)));
                }
                else
                {
                    groups.Add(new(id, name, new AzureResourceGroup(subscriptionId, name)));
                }
            }
        }
    }

    // Sorted on the query's own key, the lower-cased name; comparing upper-cased names would put '_' after the letters.
    private static List<T> Ordered<T>(List<Row<T>> rows, int max) =>
        [.. rows.OrderBy(row => row.Name.ToLowerInvariant(), StringComparer.Ordinal).ThenBy(row => row.Id, StringComparer.Ordinal).Take(max).Select(row => row.Value)];

    private static string RequiredString(JsonElement row, string property) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new AzureScopeDirectoryException(AzureScopeFailure.UnreadableAnswer);

    private sealed record Row<T>(string Id, string Name, T Value);
}
