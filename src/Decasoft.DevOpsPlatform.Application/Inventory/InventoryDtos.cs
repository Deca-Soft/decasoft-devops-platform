using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>One row of the inventory grid. Name, type and tags come from Azure: untrusted text, shown encoded.</summary>
public sealed record InventoryItemDto(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    string ResourceId,
    DateTimeOffset LastSeenAtUtc);

/// <summary>The latest inventory scan, for the "last scan" line of the page.</summary>
public sealed record InventoryScanDto(
    string ResourceGroup,
    InventoryScanStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int ItemsSeen,
    int ItemsRemoved);

/// <summary>Projections passed to the repositories: property access and constructors only (docs/17).</summary>
internal static class InventoryProjections
{
    public static readonly Expression<Func<InventoryItem, InventoryItemDto>> Row = i =>
        new InventoryItemDto(i.Id, i.Name, i.Type, i.ResourceGroup, i.Location, i.ResourceId, i.LastSeenAtUtc);

    public static readonly Expression<Func<InventoryScan, InventoryScanDto>> Scan = s =>
        new InventoryScanDto(s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved);
}
