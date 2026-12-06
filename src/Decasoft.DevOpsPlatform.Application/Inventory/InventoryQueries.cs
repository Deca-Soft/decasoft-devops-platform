using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

// Every reader sees the whole inventory until the visible scopes come from ICurrentUser; they are then added
// to the filter here, never from the UI (docs/12 options A–D).
public sealed class InventoryQueries(IInventoryItemRepository items, IInventoryScanRepository scans, IAuthorizer authorizer)
{
    public Task<IReadOnlyList<InventoryItemDto>> ListPageAsync(
        InventoryItemFilter filter,
        PageRequest<InventoryItemSort> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        authorizer.Demand(AppAction.ReadInventory);
        return items.ListPageAsync(Normalize(filter), page, InventoryProjections.Row, cancellationToken);
    }

    public Task<int> CountAsync(InventoryItemFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        authorizer.Demand(AppAction.ReadInventory);
        return items.CountAsync(Normalize(filter), cancellationToken);
    }

    public Task<IReadOnlyList<string>> ListTypesAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return items.ListTypesAsync(cancellationToken);
    }

    public Task<InventoryScanDto?> GetLatestScanAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return scans.GetLatestAsync(InventoryProjections.Scan, cancellationToken);
    }

    public Task<IReadOnlyList<InventoryScanDto>> ListLatestFailedScanPerGroupAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return scans.ListLatestFailedPerGroupAsync(InventoryProjections.Scan, cancellationToken);
    }

    public Task<IReadOnlyList<InventoryScanDto>> ListLatestRemovalRunAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return scans.ListLatestRemovalRunAsync(InventoryProjections.Scan, cancellationToken);
    }

    // Trimmed so equal filters compare equal.
    internal static InventoryItemFilter Normalize(InventoryItemFilter filter) => new(
        Clean(filter.ResourceGroup),
        Clean(filter.Type),
        Clean(filter.NameContains));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
