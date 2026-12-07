using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Time;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

/// <param name="CanApprove">Whether to offer the approve button; the server checks the role again on the click.</param>
/// <param name="ApprovalText">Null while no approval was given.</param>
public sealed record InventoryRemovalRefusalViewModel(
    int InventoryRemovalRefusalId,
    int Version,
    InventoryRemovalGuard Guard,
    Guid? SubscriptionId,
    string? ResourceGroup,
    TimedText Text,
    TimedText? ApprovalText,
    bool CanApprove);

public static class InventoryRemovalRefusalMapper
{
    private const int GroupsNamedMax = 5;

    public static InventoryRemovalRefusalViewModel ToViewModel(this InventoryRemovalRefusalDto dto, bool canApprove, DateTimeOffset nowUtc, string? timeZoneId, bool hidingTypes = false)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var lapsed = dto.Status == InventoryRemovalRefusalStatus.Approved && nowUtc >= dto.ApprovalExpiresAtUtc;
        var refusedAt = LocalTimeFormatter.Format(dto.RefusedAtUtc, timeZoneId);
        var hint = InventoryViewModelMapper.HiddenTypesHint(hidingTypes);
        var text = (dto.Guard, dto.Reason) switch
        {
            (InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.NoGroupConfigured) =>
                TimedText.Of($"Removing the resource groups no longer inventoried was refused at {refusedAt}: no project has an environment and Inventory:ResourceGroups lists no resource group. Nothing was deleted."),
            (InventoryRemovalGuard.UnconfiguredGroups, InventoryRemovalRefusalReason.TooManyGroups) =>
                TimedText.Of($"Removing the resource groups no longer inventoried was refused at {refusedAt}: there are too many resource groups to judge it. Nothing was deleted."),
            (InventoryRemovalGuard.UnconfiguredGroups, _) =>
                TimedText.Of($"Removing the resource groups that are no longer a project environment or in Inventory:ResourceGroups ({NameGroups(dto.RemovedGroups)}) was refused at {refusedAt}: it would delete {dto.Removing} of {dto.Total} resources, which looks like a mistake in the environments or the configuration. Nothing was deleted.{hint}"),
            _ => TimedText.FromText($"The last scan of {dto.ResourceGroup} would remove {dto.Removing} of its {dto.Total} resources, which usually means lost read access. Nothing was deleted.{hint}"),
        };
        var approval = dto switch
        {
            { Status: InventoryRemovalRefusalStatus.Approved, ApprovedAtUtc: { } at, ApprovalExpiresAtUtc: { } until } when !lapsed =>
                TimedText.Of($"An Admin approved this removal at {LocalTimeFormatter.Format(at, timeZoneId)}. The next run deletes exactly these {dto.Removing} resources if they are still the ones to go; the approval ends with that run or at {LocalTimeFormatter.Format(until, timeZoneId)}.{hint}"),
            { ApprovedAtUtc: { } at } when lapsed => TimedText.Of($"The approval given at {LocalTimeFormatter.Format(at, timeZoneId)} expired unused."),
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
}
