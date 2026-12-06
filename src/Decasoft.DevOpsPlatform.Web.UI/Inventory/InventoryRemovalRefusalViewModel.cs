using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

/// <param name="CanApprove">Whether to offer the approve button; the server checks the role again on the click.</param>
/// <param name="ApprovalText">Null while no approval was given.</param>
public sealed record InventoryRemovalRefusalViewModel(
    int InventoryRemovalRefusalId,
    int Version,
    InventoryRemovalGuard Guard,
    Guid? SubscriptionId,
    string? ResourceGroup,
    string Text,
    string? ApprovalText,
    bool CanApprove);

public static class InventoryRemovalRefusalMapper
{
    public static InventoryRemovalRefusalViewModel ToViewModel(this InventoryRemovalRefusalDto dto, bool canApprove, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var lapsed = dto.Status == InventoryRemovalRefusalStatus.Approved && nowUtc >= dto.ApprovalExpiresAtUtc;
        var text = dto.Guard == InventoryRemovalGuard.UnconfiguredGroups
            ? $"Removing the resource groups no longer configured in Inventory:ResourceGroups was refused at {FormatUtc(dto.RefusedAtUtc)}: it would delete {dto.Removing} of {dto.Total} resources, which looks like a configuration mistake. Nothing was deleted."
            : $"The last scan of {dto.ResourceGroup} would remove {dto.Removing} of its {dto.Total} resources, which usually means lost read access. Nothing was deleted.";
        string? approval = dto switch
        {
            { Status: InventoryRemovalRefusalStatus.Approved, ApprovedAtUtc: { } at, ApprovalExpiresAtUtc: { } until } when !lapsed =>
                $"An Admin approved this removal at {FormatUtc(at)}. The next run deletes these {dto.Removing} resources if it finds the same counts; the approval ends with that run or at {FormatUtc(until)}.",
            { ApprovedAtUtc: { } at } when lapsed => $"The approval given at {FormatUtc(at)} expired unused.",
            _ => null,
        };
        var awaitsApproval = dto.Status == InventoryRemovalRefusalStatus.Refused || lapsed;
        return new InventoryRemovalRefusalViewModel(
            dto.InventoryRemovalRefusalId, dto.Version, dto.Guard, dto.SubscriptionId, dto.ResourceGroup, text, approval, canApprove && awaitsApproval);
    }

    /// <summary>The refusal behind a failed scan's line, when that scan was refused for its removals.</summary>
    public static InventoryRemovalRefusalViewModel? ForScan(IReadOnlyList<InventoryRemovalRefusalViewModel> refusals, InventoryScanDto scan)
    {
        ArgumentNullException.ThrowIfNull(refusals);
        ArgumentNullException.ThrowIfNull(scan);
        return scan is { Status: InventoryScanStatus.Failed, FailureCode: InventoryScan.RemovalImplausibleCode }
            ? refusals.FirstOrDefault(r => r.Guard == InventoryRemovalGuard.GroupScan && r.SubscriptionId == scan.SubscriptionId
                && string.Equals(r.ResourceGroup, scan.ResourceGroup, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    // The server doesn't know the viewer's time zone yet, so times are shown in UTC and say so.
    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
