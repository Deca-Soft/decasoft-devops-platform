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
    string LastSeen,
    bool Unmapped = false);

/// <summary>In the order the page stacks them: failures first, information last.</summary>
public enum InventoryStatusKind
{
    Failed,
    Missed,
    NotScannedYet,
    Information,
}

public sealed record InventoryStatusLine(string Text, InventoryStatusKind Kind);

public sealed record InventoryEmptyState(string Title, string Text, bool OffersClear);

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
            FormatUtc(dto.LastSeenAtUtc),
            dto.Unmapped);
    }

    /// <summary>Null while rows may still show; an empty list then says why, in the user's own terms.</summary>
    public static InventoryEmptyState DescribeEmpty(InventoryVisibilityDto visibility, bool filtered)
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

        return filtered
            ? new("No resources match these filters", "Change or clear the filters to see more.", OffersClear: true)
            : new("No resources yet", "The list fills in after the next scan of your projects' resource groups.", OffersClear: false);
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

    public static string DescribeScan(InventoryScanDto? scan, InventoryUnscannedGroupsDto unscanned, bool isConfigured)
    {
        ArgumentNullException.ThrowIfNull(unscanned);

        // Only a Running scan of a finished run is listed as unscanned, so this one stopped and was never marked Failed.
        return isConfigured && scan is { Status: InventoryScanStatus.Running } && unscanned.Groups.Any(g => IsGroupOf(g, scan))
            ? $"The last scan of {scan.ResourceGroup} started at {FormatUtc(scan.StartedAtUtc)} and never finished; the list shows its data from then or earlier."
            : DescribeScan(scan, isConfigured);
    }

    private static bool IsGroupOf(InventoryUnscannedGroupDto group, InventoryScanDto scan) =>
        group.SubscriptionId == scan.SubscriptionId && string.Equals(group.ResourceGroup, scan.ResourceGroup, StringComparison.OrdinalIgnoreCase);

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

    public static IReadOnlyList<string> DescribeOtherFailedGroups(
        InventoryScanDto? latest,
        IReadOnlyList<InventoryScanDto> failedPerGroup,
        InventoryUnscannedGroupsDto unscanned,
        bool isConfigured) =>
        [.. DescribeOtherGroups(latest, failedPerGroup, unscanned, isConfigured).Select(line => line.Text)];

    /// <summary>The unscanned lines judge the latest finished run only, so a scan in progress shows as "Scanning" instead.</summary>
    public static IReadOnlyList<InventoryStatusLine> DescribeOtherGroups(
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
        // The scan line already says that a Running latest scan listed here never finished.
        var unscannedShown = unscanned.Groups.Take(InventoryScan.LatestPerGroupMaxCount)
            .Where(g => latest is not { Status: InventoryScanStatus.Running } || !IsGroupOf(g, latest))
            .ToList();
        // The latest scan's line, shown on the same page, names its group too (unless it completed).
        IEnumerable<InventoryScanDto> named = latest is { Status: not InventoryScanStatus.Completed } ? [.. shown, latest] : shown;
        var repeated = RepeatedNames([.. named.Select(s => s.ResourceGroup), .. unscannedShown.Select(g => g.ResourceGroup)]);
        List<InventoryStatusLine> lines = [.. shown.Select(s => new InventoryStatusLine(Describe(s, Label(s.SubscriptionId, s.ResourceGroup, repeated)), InventoryStatusKind.Failed))];
        if (failedPerGroup.Count > InventoryScan.LatestPerGroupMaxCount)
        {
            lines.Add(new($"Only the first {InventoryScan.LatestPerGroupMaxCount} failed resource groups are listed; more have failed.", InventoryStatusKind.Failed));
        }

        lines.AddRange(unscannedShown.Select(g => DescribeUnscanned(g, Label(g.SubscriptionId, g.ResourceGroup, repeated))));
        if (unscanned.MoreConfiguredThanChecked)
        {
            lines.Add(new($"Only the first {InventoryScan.LatestPerGroupMaxCount} configured resource groups are checked for a scan the latest run missed.", InventoryStatusKind.Information));
        }

        return lines;
    }

    private static InventoryStatusLine DescribeUnscanned(InventoryUnscannedGroupDto group, string label) =>
        group.LatestScan switch
        {
            null => new($"{label} hasn't been scanned yet; the list has no data for it.", InventoryStatusKind.NotScannedYet),
            { Status: InventoryScanStatus.Running } scan => new(
                $"{label} couldn't be scanned: its scan started at {FormatUtc(scan.StartedAtUtc)} never finished; the list shows its data from then or earlier.",
                InventoryStatusKind.Missed),
            var scan => new(
                $"{label} couldn't be scanned in the latest run; the list shows its data from {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}.",
                InventoryStatusKind.Missed),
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
