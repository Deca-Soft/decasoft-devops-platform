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

        return scan.Status switch
        {
            InventoryScanStatus.Running => $"Scanning {scan.ResourceGroup} since {FormatUtc(scan.StartedAtUtc)}…",
            // The latest scan covers one resource group only, so its counts would mislead next to the whole list.
            InventoryScanStatus.Completed => $"Read from Azure Resource Graph · last scan {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}",
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.RemovalImplausibleCode =>
                $"The last scan of {scan.ResourceGroup} stopped at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}: it would have removed most or all of the group's resources, which usually means lost read access. Nothing was deleted.",
            InventoryScanStatus.Failed when scan.FailureCode == InventoryScan.ScanIdNotNewerCode =>
                $"The last scan of {scan.ResourceGroup} stopped at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}: the inventory's scan id counter went back, so a scan can't tell which resources are gone. Nothing was deleted; an administrator must fix the scan id counter (see docs/17, \"Database\").",
            _ => $"The last scan of {scan.ResourceGroup} failed at {FormatUtc(scan.FinishedAtUtc ?? scan.StartedAtUtc)}; the list shows the previous data.",
        };
    }

    public static IReadOnlyList<string> DescribeOtherFailedGroups(InventoryScanDto? latest, IReadOnlyList<InventoryScanDto> failedPerGroup, bool isConfigured)
    {
        ArgumentNullException.ThrowIfNull(failedPerGroup);
        if (!isConfigured)
        {
            return [];
        }

        List<string> lines = [.. failedPerGroup
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .Where(s => s.Status == InventoryScanStatus.Failed && s != latest)
            .Select(s => DescribeScan(s, isConfigured))];
        if (failedPerGroup.Count > InventoryScan.LatestPerGroupMaxCount)
        {
            lines.Add($"Only the first {InventoryScan.LatestPerGroupMaxCount} failed resource groups are listed; more have failed.");
        }

        return lines;
    }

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
        // Resource group names ignore case in Azure, so "rg-a" and "RG-A" in two subscriptions are the same name twice.
        var repeated = run.GroupBy(s => s.ResourceGroup, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var atLeast = truncated ? "at least " : string.Empty;
        var names = string.Join(", ", run.Take(RemovedGroupsNamedMax)
            .Select(s => repeated.Contains(s.ResourceGroup) ? $"{s.ResourceGroup} (subscription {s.SubscriptionId})" : s.ResourceGroup));
        if (run.Count > RemovedGroupsNamedMax)
        {
            names += $" and {atLeast}{run.Count - RemovedGroupsNamedMax} more";
        }

        return $"Removed {atLeast}{run.Sum(s => s.ItemsRemoved)} resources of {names} at {FormatUtc(at)} (no longer configured in Inventory:ResourceGroups).";
    }

    // The server doesn't know the viewer's time zone yet, so times are shown in UTC and say so.
    private static string FormatUtc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("MMM d, HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
