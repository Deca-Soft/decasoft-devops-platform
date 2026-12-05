using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Inventory;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Inventory;

/// <summary>Inventory through Azure Resource Graph with the host's read-only identity.</summary>
internal sealed class ResourceGraphInventoryReader(IResourceGraphClient graph) : IInventoryReader
{
    public async Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        var response = await graph.QueryAsync(InventoryQuery.ForResourceGroup(scope), scope.SubscriptionId, continuationToken, cancellationToken)
            .ConfigureAwait(false);

        // resultTruncated without a skip token means Resource Graph could not page: rows would be lost silently.
        if (response.ResultTruncated && string.IsNullOrEmpty(response.SkipToken))
        {
            throw new InvalidOperationException("Resource Graph truncated the inventory and returned no skip token.");
        }

        return new InventoryPage(Parse(response.Data), response.SkipToken, response.TotalRecords);
    }

    internal static IReadOnlyList<InventoryResource> Parse(BinaryData data)
    {
        using var document = JsonDocument.Parse(data);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Resource Graph returned rows in an unexpected format.");
        }

        var resources = new List<InventoryResource>(document.RootElement.GetArrayLength());
        foreach (var row in document.RootElement.EnumerateArray())
        {
            resources.Add(new InventoryResource(
                ResourceId: RequiredString(row, "id"),
                Name: RequiredString(row, "name"),
                Type: RequiredString(row, "type"),
                Location: OptionalString(row, "location"),
                Tags: ReadTags(row)));
        }

        return resources;
    }

    private static string RequiredString(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidOperationException($"Resource Graph row has no '{property}'.");

    private static string OptionalString(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    private static Dictionary<string, string> ReadTags(JsonElement row)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!row.TryGetProperty("tags", out var element) || element.ValueKind != JsonValueKind.Object)
        {
            return tags;
        }

        foreach (var tag in element.EnumerateObject())
        {
            tags[tag.Name] = tag.Value.ValueKind == JsonValueKind.String ? tag.Value.GetString()! : tag.Value.GetRawText();
        }

        return tags;
    }
}
