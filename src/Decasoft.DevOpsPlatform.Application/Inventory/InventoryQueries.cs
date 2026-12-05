using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

// Until Entra sign-in exists every reader sees the whole inventory. Then the visible scopes are added to the
// filter here, from ICurrentUser, never from the UI (docs/12 options A–D).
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

    public Task<IReadOnlyList<InventoryScanDto>> ListLatestScanPerGroupAsync(CancellationToken cancellationToken) =>
        scans.ListLatestPerGroupAsync(InventoryProjections.Scan, cancellationToken);

    // Trimmed so equal filters compare equal.
    internal static InventoryItemFilter Normalize(InventoryItemFilter filter) => new(
        Clean(filter.ResourceGroup),
        Clean(filter.Type),
        Clean(filter.NameContains));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
