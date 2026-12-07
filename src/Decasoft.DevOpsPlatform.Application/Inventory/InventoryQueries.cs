using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="Kind">What the user's roles let them see.</param>
/// <param name="SeesAnyEnvironment">Whether any environment is visible: false explains an empty list to a user who sees only mapped groups.</param>
public sealed record InventoryVisibilityDto(InventoryScopeKind Kind, bool SeesAnyEnvironment);

// The visible scope comes from ICurrentUser through the resolver, never from the UI (docs/17 "Grids and large reads").
public sealed class InventoryQueries(
    IInventoryItemRepository items,
    IInventoryScanRepository scans,
    IProjectEnvironmentRepository environments,
    IAuthorizer authorizer,
    IVisibleScopeResolver visibility)
{
    public async Task<IReadOnlyList<InventoryItemDto>> ListPageAsync(
        InventoryItemFilter filter,
        PageRequest<InventoryItemSort> page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        authorizer.Demand(AppAction.ReadInventory);
        var scope = visibility.Resolve();
        var rows = await items.ListPageAsync(Normalize(filter), scope, page, InventoryProjections.Row, cancellationToken).ConfigureAwait(false);
        if (scope.Kind == InventoryScopeKind.All)
        {
            rows = await MarkUnmappedAsync(rows, cancellationToken).ConfigureAwait(false);
        }

        return await MarkSharedAsync(rows, withNames: scope.Kind >= InventoryScopeKind.Mapped, cancellationToken).ConfigureAwait(false);
    }

    public Task<int> CountAsync(InventoryItemFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        authorizer.Demand(AppAction.ReadInventory);
        return items.CountAsync(Normalize(filter), visibility.Resolve(), cancellationToken);
    }

    public async Task<InventoryVisibilityDto> GetVisibilityAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var scope = visibility.Resolve();
        return new InventoryVisibilityDto(scope.Kind, await environments.AnyVisibleAsync(scope, cancellationToken).ConfigureAwait(false));
    }

    public Task<IReadOnlyList<string>> ListTypesAsync(bool includeHidden, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return items.ListTypesAsync(visibility.Resolve(), includeHidden, cancellationToken);
    }

    public Task<InventoryScanDto?> GetLatestScanAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return scans.GetLatestAsync(visibility.Resolve(), InventoryProjections.Scan, cancellationToken);
    }

    public Task<IReadOnlyList<InventoryScanDto>> ListLatestFailedScanPerGroupAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return scans.ListLatestFailedPerGroupAsync(visibility.Resolve(), InventoryProjections.Scan, cancellationToken);
    }

    /// <summary>Empty unless the user sees every group (Sebs, DOP-76: the removal line is the Admin's).</summary>
    public async Task<IReadOnlyList<InventoryScanDto>> ListLatestRemovalRunAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return visibility.Resolve().Kind == InventoryScopeKind.All
            ? await scans.ListLatestRemovalRunAsync(InventoryProjections.Scan, cancellationToken).ConfigureAwait(false)
            : [];
    }

    // Trimmed so equal filters compare equal.
    internal static InventoryItemFilter Normalize(InventoryItemFilter filter) => new(
        Clean(filter.ResourceGroup),
        Clean(filter.Type),
        Clean(filter.NameContains),
        filter.IncludeHidden);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<IReadOnlyList<InventoryItemDto>> MarkUnmappedAsync(IReadOnlyList<InventoryItemDto> rows, CancellationToken cancellationToken)
    {
        var mapped = new HashSet<InventoryGroupKey>(GroupKeyComparer.Instance);
        var groups = rows.Select(r => new InventoryGroupKey(r.SubscriptionId, r.ResourceGroup)).Distinct(GroupKeyComparer.Instance).ToList();
        foreach (var chunk in groups.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            mapped.UnionWith(await environments.ListVisibleAmongAsync(InventoryScope.Mapped, chunk, cancellationToken).ConfigureAwait(false));
        }

        return [.. rows.Select(r => mapped.Contains(new InventoryGroupKey(r.SubscriptionId, r.ResourceGroup)) ? r : r with { Unmapped = true })];
    }

    // A member learns that other projects use the group, never which: their names are outside the member's scope (docs/23 §5).
    private async Task<IReadOnlyList<InventoryItemDto>> MarkSharedAsync(IReadOnlyList<InventoryItemDto> rows, bool withNames, CancellationToken cancellationToken)
    {
        var shared = new Dictionary<InventoryGroupKey, SharedGroup>(GroupKeyComparer.Instance);
        var groups = rows.Select(r => new InventoryGroupKey(r.SubscriptionId, r.ResourceGroup)).Distinct(GroupKeyComparer.Instance).ToList();
        foreach (var chunk in groups.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            foreach (var group in await environments.ListSharedAmongAsync(chunk, cancellationToken).ConfigureAwait(false))
            {
                shared[group.Group] = group;
            }
        }

        return
        [
            .. rows.Select(r => shared.TryGetValue(new InventoryGroupKey(r.SubscriptionId, r.ResourceGroup), out var group)
                ? r with { Sharing = withNames ? SharedGroupNames.All(group) : SharedGroupDto.Unnamed }
                : r),
        ];
    }
}

/// <summary>Same subscription, and the same group by <see cref="ResourceGroupNames"/>, the rule the database applies too.</summary>
internal sealed class GroupKeyComparer : IEqualityComparer<InventoryGroupKey>
{
    public static GroupKeyComparer Instance { get; } = new();

    public bool Equals(InventoryGroupKey? x, InventoryGroupKey? y) =>
        x is not null && y is not null && x.SubscriptionId == y.SubscriptionId && ResourceGroupNames.Same(x.ResourceGroup, y.ResourceGroup);

    public int GetHashCode(InventoryGroupKey obj) =>
        HashCode.Combine(obj.SubscriptionId, ResourceGroupNames.Comparer.GetHashCode(obj.ResourceGroup));
}
