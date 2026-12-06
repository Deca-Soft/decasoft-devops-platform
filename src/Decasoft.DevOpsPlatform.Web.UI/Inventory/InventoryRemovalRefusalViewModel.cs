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
    private const int GroupsNamedMax = 5;

    public static InventoryRemovalRefusalViewModel ToViewModel(this InventoryRemovalRefusalDto dto, bool canApprove, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var lapsed = dto.Status == InventoryRemovalRefusalStatus.Approved && nowUtc >= dto.ApprovalExpiresAtUtc;
        var refusedAt = FormatUtc(dto.RefusedAtUtc);
        var text = (dto.Guard, dto.Reason) switch
        {
            (InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.NoGroupConfigured) =>
                $"Removing the resource groups no longer configured was refused at {refusedAt}: no resource group is configured in Inventory:ResourceGroups. Nothing was deleted.",
            (InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.TooManyGroups) =>
                $"Removing the resource groups no longer configured was refused at {refusedAt}: there are too many resource groups to judge it. Nothing was deleted.",
            (InventoryRemovalGuard.UnconfiguredGroups, _) =>
                $"Removing the resource groups no longer configured in Inventory:ResourceGroups ({NameGroups(dto.RemovedGroups)}) was refused at {refusedAt}: it would delete {dto.Removing} of {dto.Total} resources, which looks like a configuration mistake. Nothing was deleted.",
            _ => $"The last scan of {dto.ResourceGroup} would remove {dto.Removing} of its {dto.Total} resources, which usually means lost read access. Nothing was deleted.",
        };
        string? approval = dto switch
        {
            { Status: InventoryRemovalRefusalStatus.Approved, ApprovedAtUtc: { } at, ApprovalExpiresAtUtc: { } until } when !lapsed =>
                $"An Admin approved this removal at {FormatUtc(at)}. The next run deletes exactly these {dto.Removing} resources if they are still the ones to go; the approval ends with that run or at {FormatUtc(until)}.",
            { ApprovedAtUtc: { } at } when lapsed => $"The approval given at {FormatUtc(at)} expired unused.",
            _ => null,
        };
        var awaitsApproval = dto.Status == InventoryRemovalRefusalStatus.Refused || lapsed;
        return new InventoryRemovalRefusalViewModel(
            dto.InventoryRemovalRefusalId, dto.Version, dto.Guard, dto.SubscriptionId, dto.ResourceGroup, text, approval, canApprove && dto.IsApprovable && awaitsApproval);
    }

    /// <summary>The page's words for an approval the server refused because the refusal changed; null for any other code.</summary>
    public static string? DescribeApprovalConflict(string code) => code switch
    {
        InventoryRemovalRefusal.VersionConflictCode or InventoryRemovalRefusal.NotRefusedCode or InventoryRemovalRefusal.NotApprovableCode =>
            "This refused removal changed after the page loaded it, so it wasn't approved. Check it again; the page now shows its latest state.",
        _ => null,
    };

    // Lines are "subscription/group:rows" (InventoryRemovalRefusal.DescribeGroups); a group name has no '/' or ':'.
    private static string NameGroups(string? removedGroups)
    {
        var names = (removedGroups ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line[(line.IndexOf('/', StringComparison.Ordinal) + 1)..line.LastIndexOf(':')])
            .ToList();
        var named = string.Join(", ", names.Take(GroupsNamedMax));
        return names.Count > GroupsNamedMax ? $"{named} and {names.Count - GroupsNamedMax} more" : named;
    }

    // The server doesn't know the viewer's time zone yet, so times are shown in UTC and say so.
    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
