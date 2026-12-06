using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>Every text field comes from Azure: untrusted, always rendered encoded, never as markup.</summary>
public sealed record InventoryItemDto(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    string ResourceId,
    DateTimeOffset LastSeenAtUtc);

public sealed record InventoryScanDto(
    Guid SubscriptionId,
    string ResourceGroup,
    InventoryScanStatus Status,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    int ItemsSeen,
    int ItemsRemoved,
    string? FailureCode,
    InventoryScanKind Kind);

// Property access and constructors only: the repositories translate these to SQL.
internal static class InventoryProjections
{
    public static readonly Expression<Func<InventoryItem, InventoryItemDto>> Row = i =>
        new InventoryItemDto(i.Id, i.Name, i.Type, i.ResourceGroup, i.Location, i.ResourceId, i.LastSeenAtUtc);

    public static readonly Expression<Func<InventoryScan, InventoryScanDto>> Scan = s =>
        new InventoryScanDto(s.SubscriptionId, s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode, s.Kind);
}
