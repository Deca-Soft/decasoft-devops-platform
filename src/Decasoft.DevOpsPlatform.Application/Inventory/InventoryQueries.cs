using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>
/// Reads for the inventory page. A page call never counts; the grid asks for the count separately and
/// only when the filter changes (docs/17, "Total count").
/// Visibility: until Entra sign-in exists every reader sees the whole inventory. When it arrives, the
/// visible scopes are added to the filter here, from ICurrentUser, never from the UI (docs/12 options A–D).
/// </summary>
public sealed class InventoryQueries(IInventoryItemRepository items, IInventoryScanRepository scans)
{
    public Task<IReadOnlyList<InventoryItemDto>> ListPageAsync(
        InventoryItemFilter filter,
        PageRequest<InventoryItemSort> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        return items.ListPageAsync(Normalize(filter), page, InventoryProjections.Row, cancellationToken);
    }

    public Task<int> CountAsync(InventoryItemFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return items.CountAsync(Normalize(filter), cancellationToken);
    }

    public Task<InventoryScanDto?> GetLatestScanAsync(CancellationToken cancellationToken) =>
        scans.GetLatestAsync(InventoryProjections.Scan, cancellationToken);

    /// <summary>Blank text means "no filter"; surrounding spaces are dropped so equal filters compare equal.</summary>
    internal static InventoryItemFilter Normalize(InventoryItemFilter filter) => new(
        Clean(filter.ResourceGroup),
        Clean(filter.Type),
        Clean(filter.NameContains));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
