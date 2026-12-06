using System.Globalization;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Web.UI.Inventory;

public sealed record InventoryRowViewModel(
    int InventoryItemId,
    string Name,
    string Type,
    string ResourceGroup,
    string Location,
    string LastSeen);

public static class InventoryViewModelMapper
{
    private const int RemovedGroupsNamedMax = 5;

    public static InventoryRowViewModel ToViewModel(this InventoryItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new InventoryRowViewModel(
            dto.InventoryItemId,
            dto.Name,
            dto.Type,
            dto.ResourceGroup,
            string.IsNullOrEmpty(dto.Location) ? "—" : dto.Location,
            FormatUtc(dto.LastSeenAtUtc));
    }

    public static string DescribeScan(InventoryScanDto? scan, bool isConfigured)
    {
        if (!isConfigured)
        {
            return "No resource group is configured for the inventory yet (Inventory:ResourceGroups).";
        }

        if (scan is null)
        {
            return "Not scanned yet. The first scan starts with the app.";
        }

        return Describe(scan, scan.ResourceGroup);
    }

    private static string Describe(InventoryScanDto scan, string group) =>
        scan.Status switch
        {
            InventoryScanStatus.Running => $"Scanning {group} since {FormatUtc(scan.StartedAtUtc)}…",
            // The latest scan covers one resource group only, so its counts would mislead next to the whole list.
            InventoryScanStatus.Completed => $"Read from Azure Resource Graph · last scan {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}",
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.RemovalImplausibleCode =>
                $"The last scan of {group} stopped at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}: it would have removed most or all of the group's resources, which usually means lost read access. Nothing was deleted.",
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.ScanIdNotNewerCode =>
                $"The last scan of {group} stopped at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}: the inventory's scan id counter went back, so a scan can't tell which resources are gone. Nothing was deleted; an administrator must fix the scan id counter (see docs/17, \"Database\").",
            _ => $"The last scan of {group} failed at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}; the list shows the previous data.",
        };

    public static IReadOnlyList<string> DescribeOtherFailedGroups(InventoryScanDto? latest, IReadOnlyList<InventoryScanDto> failedPerGroup, bool isConfigured) =>
        DescribeOtherFailedGroups(latest, failedPerGroup, InventoryUnscannedGroupsDto.None, isConfigured);

    /// <summary>
    /// The failed groups' lines, then a "couldn't be scanned" line for each configured group the latest run did not scan,
    /// with the date of the data the list still shows for it. The latest run is every record after the newest one that
    /// is not its group's newest, by id: a run in progress still counts the previous run's scans of the groups it hasn't
    /// reached, so they don't show here, and a group with a Running scan that is the newest record shows as "Scanning".
    /// </summary>
    public static IReadOnlyList<string> DescribeOtherFailedGroups(
        InventoryScanDto? latest,
        IReadOnlyList<InventoryScanDto> failedPerGroup,
        InventoryUnscannedGroupsDto unscanned,
        bool isConfigured)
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
        var unscannedShown = unscanned.Groups.Take(InventoryScan.LatestPerGroupMaxCount).ToList();
        // The latest scan's line, shown on the same page, names its group too (unless it completed).
        IEnumerable<InventoryScanDto> named = latest is { Status: not InventoryScanStatus.Completed } ? [.. shown, latest] : shown;
        var repeated = RepeatedNames([.. named.Select(s => s.ResourceGroup), .. unscannedShown.Select(g => g.ResourceGroup)]);
        List<string> lines = [.. shown.Select(s => Describe(s, Label(s.SubscriptionId, s.ResourceGroup, repeated)))];
        if (failedPerGroup.Count > InventoryScan.LatestPerGroupMaxCount)
        {
            lines.Add($"Only the first {InventoryScan.LatestPerGroupMaxCount} failed resource groups are listed; more have failed.");
        }

        lines.AddRange(unscannedShown.Select(g => DescribeUnscanned(g, Label(g.SubscriptionId, g.ResourceGroup, repeated))));
        if (unscanned.MoreNotListed || unscanned.Groups.Count > InventoryScan.LatestPerGroupMaxCount)
        {
            lines.Add($"More resource groups are configured than this check covers ({InventoryScan.LatestPerGroupMaxCount}); some that couldn't be scanned may not be listed.");
        }

        return lines;
    }

    private static string DescribeUnscanned(InventoryUnscannedGroupDto group, string label) =>
        group.LatestScan switch
        {
            null => $"{label} couldn't be scanned yet; the list has no data for it.",
            { Status: InventoryScanStatus.Running } scan =>
                $"{label} couldn't be scanned: its scan started at {FormatUtc(scan.StartedAtUtc)} never finished; the list shows its data from then or earlier.",
            var scan => $"{label} couldn't be scanned in the latest run; the list shows its data from {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}.",
        };

    public static string? DescribeLatestRemoval(IReadOnlyList<InventoryScanDto> latestRemovalRun, bool isConfigured)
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
            .OrderBy(s => s.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.SubscriptionId).ToList();
        var repeated = RepeatedNames(run.Select(s => s.ResourceGroup));
        var atLeast = truncated ? "at least " : string.Empty;
        var names = string.Join(", ", run.Take(RemovedGroupsNamedMax).Select(s => Label(s.SubscriptionId, s.ResourceGroup, repeated)));
        if (run.Count > RemovedGroupsNamedMax)
        {
            names += $" and {atLeast}{run.Count - RemovedGroupsNamedMax} more";
        }

        return $"Removed {atLeast}{run.Sum(s => s.ItemsRemoved)} resources of {names} at {FormatUtc(at)} (no longer configured in Inventory:ResourceGroups).";
    }

    // Resource group names ignore case in Azure, so "rg-a" and "RG-A" in two subscriptions are the same name twice.
    private static HashSet<string> RepeatedNames(IEnumerable<string> resourceGroups) =>
        resourceGroups.GroupBy(g => g, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Label(Guid subscriptionId, string resourceGroup, HashSet<string> repeated) =>
        repeated.Contains(resourceGroup) ? $"{resourceGroup} (subscription {subscriptionId})" : resourceGroup;

    // The server doesn't know the viewer's time zone yet, so times are shown in UTC and say so.
    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
