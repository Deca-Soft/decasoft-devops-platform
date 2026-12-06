using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="CanRequest">Whether the current user may ask for a scan; the request is checked again when made.</param>
public sealed record InventoryScanAccess(bool IsConfigured, bool CanRequest);

/// <summary>
/// "Scan now", and which configured groups the scans missed, for the current user. Pages reach the sync trigger only
/// through here.
/// </summary>
public sealed class InventoryScanRequests(IInventorySyncTrigger trigger, IInventoryScanRepository scans, IAuthorizer authorizer)
{
    public Task<InventoryScanAccess> GetAccessAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return Task.FromResult(new InventoryScanAccess(trigger.IsConfigured, authorizer.IsAllowed(AppAction.RequestInventoryScan)));
    }

    public Task RequestScanAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.RequestInventoryScan);
        trigger.RequestScan();
        return Task.CompletedTask;
    }

    /// <summary>
    /// The configured groups the latest run did not scan (see <see cref="InventoryLatestRun"/>): the newest scan completed
    /// before that run; or it is still Running but isn't the newest record, so it stopped and couldn't be marked Failed;
    /// or the group has no scan and none is running. A group whose newest scan failed is left to the failed-groups list.
    /// </summary>
    public async Task<InventoryUnscannedGroupsDto> ListUnscannedGroupsAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var configured = trigger.ConfiguredGroups
            .DistinctBy(g => (g.SubscriptionId, g.ResourceGroupName.ToUpperInvariant()))
            .ToList();
        if (configured.Count == 0)
        {
            return InventoryUnscannedGroupsDto.None;
        }

        var run = await scans.GetLatestRunAsync(cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            // Nothing was ever scanned: the scan line already says so.
            return InventoryUnscannedGroupsDto.None;
        }

        var latest = await scans.ListLatestInGroupsAsync(
            [.. configured.Select(g => g.SubscriptionId).Distinct()],
            [.. configured.Select(g => g.ResourceGroupName).Distinct(StringComparer.OrdinalIgnoreCase)],
            InventoryProjections.ScanWithId,
            cancellationToken).ConfigureAwait(false);
        var cut = latest.Count > InventoryScan.LatestPerGroupMaxCount;
        var known = latest.Take(InventoryScan.LatestPerGroupMaxCount).ToList();

        var groups = new List<InventoryUnscannedGroupDto>();
        foreach (var group in configured)
        {
            var newest = known.FirstOrDefault(s => s.Scan.SubscriptionId == group.SubscriptionId
                && string.Equals(s.Scan.ResourceGroup, group.ResourceGroupName, StringComparison.OrdinalIgnoreCase));
            if (newest is null || newest.Scan.Kind == InventoryScanKind.Removal)
            {
                // A group missing from a cut read may just sort after the cap.
                if (!cut && !run.NewestIsRunning)
                {
                    groups.Add(new InventoryUnscannedGroupDto(group.SubscriptionId, group.ResourceGroupName, LatestScan: null));
                }
            }
            else if (MissedLatestRun(newest, run))
            {
                groups.Add(new InventoryUnscannedGroupDto(newest.Scan.SubscriptionId, newest.Scan.ResourceGroup, newest.Scan));
            }
        }

        var ordered = groups.OrderBy(g => g.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.SubscriptionId).ToList();
        return new InventoryUnscannedGroupsDto(
            [.. ordered.Take(InventoryScan.LatestPerGroupMaxCount)],
            MoreNotListed: cut || ordered.Count > InventoryScan.LatestPerGroupMaxCount);
    }

    // One job runs the groups one after another, so a Running scan with any record after it will never finish.
    private static bool MissedLatestRun(InventoryScanWithId newest, InventoryLatestRun run) => newest.Scan.Status switch
    {
        InventoryScanStatus.Running => newest.InventoryScanId != run.NewestRecordId,
        InventoryScanStatus.Completed => newest.InventoryScanId <= run.StartsAfterRecordId,
        _ => false,
    };
}
