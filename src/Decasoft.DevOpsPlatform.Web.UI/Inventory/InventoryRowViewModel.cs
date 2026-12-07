using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Web.UI.Projects;
using Decasoft.DevOpsPlatform.Web.UI.Time;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

public sealed record InventoryRowViewModel(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    DisplayTime LastSeen,
    bool Unmapped = false,
    string? SharedTitle = null);

/// <summary>In the order the page stacks them: failures first, information last.</summary>
public enum InventoryStatusKind
{
    Failed,
    Missed,
    NotScannedYet,
    Information,
}

public sealed record InventoryStatusLine(TimedText Text, InventoryStatusKind Kind);

public sealed record InventoryEmptyState(string Title, string Text, bool OffersClear);

public static class InventoryViewModelMapper
{
    private const int RemovedGroupsNamedMax = 5;

    public static InventoryRowViewModel ToViewModel(this InventoryItemDto dto, string? timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new InventoryRowViewModel(
            dto.InventoryItemId,
            dto.Name,
            dto.Type,
            dto.ResourceGroup,
            string.IsNullOrEmpty(dto.Location) ? "—" : dto.Location,
            LocalTimeFormatter.Format(dto.LastSeenAtUtc, timeZoneId),
            dto.Unmapped,
            dto.Sharing is { } sharing ? SharedGroupText.ForInventory(sharing) : null);
    }

    /// <summary>
    /// What an empty list says, in the user's own terms: why their scope holds nothing, that only hidden types are there
    /// (<paramref name="hiddenRows"/>), or that the filters match nothing.
    /// </summary>
    public static InventoryEmptyState DescribeEmpty(InventoryVisibilityDto visibility, bool filtered, int hiddenRows = 0)
    {
        ArgumentNullException.ThrowIfNull(visibility);
        if (visibility.Kind == InventoryScopeKind.Member && !visibility.SeesAnyEnvironment)
        {
            return new("You aren't in any project yet",
                "You see the resources of the projects you're a member of. Ask an Admin to add you to a project.", OffersClear: false);
        }

        if (visibility.Kind == InventoryScopeKind.Mapped && !visibility.SeesAnyEnvironment)
        {
            return new("No resource group is mapped yet",
                "You see the resources of every project's environments, and no project has one yet. Ask an Admin to add an environment.", OffersClear: false);
        }

        if (hiddenRows > 0)
        {
            var text = hiddenRows == 1
                ? "There is 1 resource of a hidden type here. Tick Show hidden types to list it."
                : string.Create(CultureInfo.InvariantCulture, $"There are {hiddenRows} resources of hidden types here. Tick Show hidden types to list them.");
            return new(filtered ? "Only hidden types match these filters" : "Only hidden types here", text, OffersClear: filtered);
        }

        return filtered
            ? new("No resources match these filters", "Change or clear the filters to see more.", OffersClear: true)
            : new("No resources yet", "The list fills in after the next scan of your projects' resource groups.", OffersClear: false);
    }

    public static TimedText DescribeScan(InventoryScanDto? scan, bool isConfigured, string? timeZoneId)
    {
        if (!isConfigured)
        {
            return TimedText.FromText("No resource group is configured for the inventory yet (Inventory:ResourceGroups).");
        }

        if (scan is null)
        {
            return TimedText.FromText("Not scanned yet. The first scan starts with the app.");
        }

        return Describe(scan, scan.ResourceGroup, timeZoneId);
    }

    public static TimedText DescribeScan(InventoryScanDto? scan, InventoryUnscannedGroupsDto unscanned, bool isConfigured, string? timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(unscanned);

        // Only a Running scan of a finished run is listed as unscanned, so this one stopped and was never marked Failed.
        return isConfigured && scan is { Status: InventoryScanStatus.Running } && unscanned.Groups.Any(g => IsGroupOf(g, scan))
            ? TimedText.Of($"The last scan of {scan.ResourceGroup} started at {LocalTimeFormatter.Format(scan.StartedAtUtc, timeZoneId)} and never finished; the list shows its data from then or earlier.")
            : DescribeScan(scan, isConfigured, timeZoneId);
    }

    private static bool IsGroupOf(InventoryUnscannedGroupDto group, InventoryScanDto scan) =>
        group.SubscriptionId == scan.SubscriptionId && ResourceGroupNames.Same(group.ResourceGroup, scan.ResourceGroup);

    private static TimedText Describe(InventoryScanDto scan, string group, string? timeZoneId)
    {
        var started = LocalTimeFormatter.Format(scan.StartedAtUtc, timeZoneId);
        var ended = LocalTimeFormatter.Format(scan.FinishedAtUtc ?? scan.StartedAtUtc, timeZoneId);
        return scan.Status switch
        {
            InventoryScanStatus.Running => TimedText.Of($"Scanning {group} since {started}…"),
            // The latest scan covers one resource group only, so its counts would mislead next to the whole list.
            InventoryScanStatus.Completed => TimedText.Of($"Read from Azure Resource Graph · last scan {ended}"),
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.RemovalImplausibleCode =>
                TimedText.Of($"The last scan of {group} stopped at {ended}: it would have removed most or all of the group's resources, which usually means lost read access. Nothing was deleted."),
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.ScanIdNotNewerCode =>
                TimedText.Of($"The last scan of {group} stopped at {ended}: the inventory's scan id counter went back, so a scan can't tell which resources are gone. Nothing was deleted; an administrator must fix the scan id counter (see docs/17, \"Database\")."),
            _ => TimedText.Of($"The last scan of {group} failed at {ended}; the list shows the previous data."),
        };
    }

    public static IReadOnlyList<string> DescribeOtherFailedGroups(InventoryScanDto? latest, IReadOnlyList<InventoryScanDto> failedPerGroup, bool isConfigured, string? timeZoneId) =>
        DescribeOtherFailedGroups(latest, failedPerGroup, InventoryUnscannedGroupsDto.None, isConfigured, timeZoneId);

    public static IReadOnlyList<string> DescribeOtherFailedGroups(
        InventoryScanDto? latest,
        IReadOnlyList<InventoryScanDto> failedPerGroup,
        InventoryUnscannedGroupsDto unscanned,
        bool isConfigured,
        string? timeZoneId) =>
        [.. DescribeOtherGroups(latest, failedPerGroup, unscanned, isConfigured, timeZoneId).Select(line => line.Text.Plain)];

    /// <summary>The unscanned lines judge the latest finished run only, so a scan in progress shows as "Scanning" instead.</summary>
    public static IReadOnlyList<InventoryStatusLine> DescribeOtherGroups(
        InventoryScanDto? latest,
        IReadOnlyList<InventoryScanDto> failedPerGroup,
        InventoryUnscannedGroupsDto unscanned,
        bool isConfigured,
        string? timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(failedPerGroup);
        ArgumentNullException.ThrowIfNull(unscanned);
        if (!isConfigured)
        {
            return [];
        }

        var shown = failedPerGroup
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .Where(s => s.Status == InventoryScanStatus.Failed && s != latest)
            .ToList();
        // The scan line already says that a Running latest scan listed here never finished.
        var unscannedShown = unscanned.Groups.Take(InventoryScan.LatestPerGroupMaxCount)
            .Where(g => latest is not { Status: InventoryScanStatus.Running } || !IsGroupOf(g, latest))
            .ToList();
        // The latest scan's line, shown on the same page, names its group too (unless it completed).
        IEnumerable<InventoryScanDto> named = latest is { Status: not InventoryScanStatus.Completed } ? [.. shown, latest] : shown;
        var repeated = RepeatedNames([.. named.Select(s => s.ResourceGroup), .. unscannedShown.Select(g => g.ResourceGroup)]);
        List<InventoryStatusLine> lines = [.. shown.Select(s => new InventoryStatusLine(Describe(s, Label(s.SubscriptionId, s.ResourceGroup, repeated), timeZoneId), InventoryStatusKind.Failed))];
        if (failedPerGroup.Count > InventoryScan.LatestPerGroupMaxCount)
        {
            lines.Add(new(TimedText.FromText($"Only the first {InventoryScan.LatestPerGroupMaxCount} failed resource groups are listed; more have failed."), InventoryStatusKind.Failed));
        }

        lines.AddRange(unscannedShown.Select(g => DescribeUnscanned(g, Label(g.SubscriptionId, g.ResourceGroup, repeated), timeZoneId)));
        if (unscanned.MoreConfiguredThanChecked)
        {
            lines.Add(new(TimedText.FromText($"Only the first {InventoryScan.LatestPerGroupMaxCount} configured resource groups are checked for a scan the latest run missed."), InventoryStatusKind.Information));
        }

        return lines;
    }

    private static InventoryStatusLine DescribeUnscanned(InventoryUnscannedGroupDto group, string label, string? timeZoneId) =>
        group.LatestScan switch
        {
            null => new(TimedText.FromText($"{label} hasn't been scanned yet; the list has no data for it."), InventoryStatusKind.NotScannedYet),
            { Status: InventoryScanStatus.Running } scan => new(
                TimedText.Of($"{label} couldn't be scanned: its scan started at {LocalTimeFormatter.Format(scan.StartedAtUtc, timeZoneId)} never finished; the list shows its data from then or earlier."),
                InventoryStatusKind.Missed),
            var scan => new(
                TimedText.Of($"{label} couldn't be scanned in the latest run; the list shows its data from {LocalTimeFormatter.Format(scan.FinishedAtUtc ?? scan.StartedAtUtc, timeZoneId)}."),
                InventoryStatusKind.Missed),
        };

    public static TimedText? DescribeLatestRemoval(IReadOnlyList<InventoryScanDto> latestRemovalRun, bool isConfigured, string? timeZoneId, bool hidingTypes = false)
    {
        ArgumentNullException.ThrowIfNull(latestRemovalRun);
        if (!isConfigured)
        {
            return null;
        }

        var truncated = latestRemovalRun.Count > InventoryScan.LatestPerGroupMaxCount;
        var removals = latestRemovalRun.Take(InventoryScan.LatestPerGroupMaxCount).Where(s => s.Kind == InventoryScanKind.Removal && s.ItemsRemoved > 0).ToList();
        if (removals.Count == 0)
        {
            return null;
        }

        // One run records every group it removes with the same time.
        var at = removals.Max(s => s.StartedAtUtc);
        var run = removals.Where(s => s.StartedAtUtc == at)
            .OrderBy(s => s.ResourceGroup, ResourceGroupNames.Comparer).ThenBy(s => s.SubscriptionId).ToList();
        var repeated = RepeatedNames(run.Select(s => s.ResourceGroup));
        var atLeast = truncated ? "at least " : string.Empty;
        var names = string.Join(", ", run.Take(RemovedGroupsNamedMax).Select(s => Label(s.SubscriptionId, s.ResourceGroup, repeated)));
        if (run.Count > RemovedGroupsNamedMax)
        {
            names += $" and {atLeast}{run.Count - RemovedGroupsNamedMax} more";
        }

        return TimedText.Of($"Removed {atLeast}{run.Sum(s => s.ItemsRemoved)} resources of {names} at {LocalTimeFormatter.Format(at, timeZoneId)} (no longer configured in Inventory:ResourceGroups).{HiddenTypesHint(hidingTypes)}");
    }

    /// <summary>For a count that took in rows of hidden types while the list leaves them out; empty otherwise.</summary>
    public static string HiddenTypesHint(bool hidingTypes) =>
        hidingTypes ? " The count may include hidden types; tick Show hidden types to list them." : string.Empty;

    // "rg-a" and "RG-A" in two subscriptions are the same name twice, so each is labelled with its subscription.
    private static HashSet<string> RepeatedNames(IEnumerable<string> resourceGroups) =>
        resourceGroups.GroupBy(g => g, ResourceGroupNames.Comparer).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(ResourceGroupNames.Comparer);

    private static string Label(Guid subscriptionId, string resourceGroup, HashSet<string> repeated) =>
        repeated.Contains(resourceGroup) ? $"{resourceGroup} (subscription {subscriptionId})" : resourceGroup;
}
