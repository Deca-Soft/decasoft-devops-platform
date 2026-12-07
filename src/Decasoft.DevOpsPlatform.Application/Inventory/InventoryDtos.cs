using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>Every text field comes from Azure: untrusted, always rendered encoded, never as markup.</summary>
/// <param name="Unmapped">The row's group has no environment; only set for a user who sees unmapped groups.</param>
/// <param name="Sharing">Set when environments of more than one project map the row's group.</param>
public sealed record InventoryItemDto(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    string ResourceId,
    DateTimeOffset LastSeenAtUtc,
    Guid SubscriptionId,
    bool Unmapped = false,
    SharedGroupDto? Sharing = null);

/// <summary>A resource group that more than one project maps.</summary>
/// <param name="ProjectNames">In name order; empty unless the user sees every mapped group (docs/23 §5).</param>
/// <param name="MoreProjects">More projects use the group than are named.</param>
public sealed record SharedGroupDto(IReadOnlyList<string> ProjectNames, bool MoreProjects)
{
    public static SharedGroupDto Unnamed { get; } = new([], MoreProjects: false);
}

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

/// <param name="LatestScan">Null when the group has never been scanned, or its rows were removed since.</param>
public sealed record InventoryUnscannedGroupDto(Guid SubscriptionId, string ResourceGroup, InventoryScanDto? LatestScan);

/// <param name="MoreConfiguredThanChecked">Only the first <see cref="InventoryScan.LatestPerGroupMaxCount"/> configured groups were checked.</param>
public sealed record InventoryUnscannedGroupsDto(IReadOnlyList<InventoryUnscannedGroupDto> Groups, bool MoreConfiguredThanChecked)
{
    public static InventoryUnscannedGroupsDto None { get; } = new([], MoreConfiguredThanChecked: false);
}

internal sealed record InventoryScanInRun(int? InventoryRunId, InventoryScanDto Scan);

// Property access and constructors only: the repositories translate these to SQL.
internal static class InventoryProjections
{
    public static readonly Expression<Func<InventoryScan, InventoryScanInRun>> ScanInRun = s =>
        new InventoryScanInRun(s.InventoryRunId, new InventoryScanDto(s.SubscriptionId, s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode, s.Kind));

    public static readonly Expression<Func<InventoryItem, InventoryItemDto>> Row = i =>
        new InventoryItemDto(i.Id, i.Name, i.Type, i.ResourceGroup, i.Location, i.ResourceId, i.LastSeenAtUtc, i.SubscriptionId, false, null);

    public static readonly Expression<Func<InventoryScan, InventoryScanDto>> Scan = s =>
        new InventoryScanDto(s.SubscriptionId, s.ResourceGroup, s.Status, s.StartedAtUtc, s.FinishedAtUtc, s.ItemsSeen, s.ItemsRemoved, s.FailureCode, s.Kind);
}
