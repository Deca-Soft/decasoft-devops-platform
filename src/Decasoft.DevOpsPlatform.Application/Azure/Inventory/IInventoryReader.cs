namespace Decasoft.DevOpsPlatform.Application.Azure.Inventory;

/// <summary>
/// Reads the resources of one resource group, one page at a time (Azure Resource Graph returns at most
/// 1000 rows per page). Implemented in Infrastructure.Azure with a read-only identity.
/// </summary>
public interface IInventoryReader
{
    /// <param name="continuationToken">Null for the first page; then the token of the previous page.</param>
    Task<InventoryPage> ReadPageAsync(ResourceGroupScope scope, string? continuationToken, CancellationToken cancellationToken);
}

/// <summary>One resource as the inventory sees it. Names and tags come from Azure: untrusted text.</summary>
public sealed record InventoryResource(
    string ResourceId,
    string Name,
    string Type,
    string Location,
    IReadOnlyDictionary<string, string> Tags);

/// <summary>One page of the inventory. <see cref="ContinuationToken"/> is null on the last page.</summary>
public sealed record InventoryPage(
    IReadOnlyList<InventoryResource> Resources,
    string? ContinuationToken,
    long TotalRecords);
