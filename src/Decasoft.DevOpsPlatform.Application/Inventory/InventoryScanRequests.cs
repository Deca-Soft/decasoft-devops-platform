using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="CanRequest">Whether the current user may ask for a scan; the request is checked again when made.</param>
public sealed record InventoryScanAccess(bool IsConfigured, bool CanRequest);

/// <summary>
/// "Scan now", and which configured groups the scans missed, for the current user. Pages reach the sync trigger only
/// through here.
/// </summary>
public sealed class InventoryScanRequests(
    IInventorySyncTrigger trigger,
    IInventoryScanRepository scans,
    IInventoryRunRepository runs,
    IProjectEnvironmentRepository environments,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility)
{
    public Task<InventoryScanAccess> GetAccessAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return Task.FromResult(new InventoryScanAccess(trigger.IsConfigured, authorizer.IsAllowed(AppAction.RequestInventoryScan)));
    }

    public async Task RequestScanAsync(CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.RequestInventoryScan, cancellationToken).ConfigureAwait(false);
        trigger.RequestScan();
    }

    /// <summary>
    /// Configured groups the user sees with no record, or whose newest is from the latest finished run or before and isn't
    /// that run's Completed scan; Failed is left to the failed line. In group, then subscription order.
    /// </summary>
    public async Task<InventoryUnscannedGroupsDto> ListUnscannedGroupsAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var (checkedGroups, moreThanChecked) = await VisibleConfiguredGroupsAsync(visibility.Resolve(), cancellationToken).ConfigureAwait(false);
        if (checkedGroups.Count == 0)
        {
            return InventoryUnscannedGroupsDto.None;
        }

        // Read before the records: records read after it can only be newer, so a run finishing in between can't make a
        // group look missed.
        var latestRunId = await runs.GetLatestFinishedAsync(r => (int?)r.Id, cancellationToken).ConfigureAwait(false);
        if (latestRunId is not { } runId)
        {
            return InventoryUnscannedGroupsDto.None;
        }

        var latest = await scans.ListLatestInGroupsAsync(checkedGroups, InventoryProjections.ScanInRun, cancellationToken).ConfigureAwait(false);

        var groups = new List<InventoryUnscannedGroupDto>();
        foreach (var group in checkedGroups)
        {
            var newest = latest.FirstOrDefault(s => SameGroup(s, group));
            if (newest is null)
            {
                groups.Add(new InventoryUnscannedGroupDto(group.SubscriptionId, group.ResourceGroup, LatestScan: null));
            }
            else if (newest.InventoryRunId is not { } scanRunId || scanRunId <= runId)
            {
                if (newest.Scan.Kind == InventoryScanKind.Removal)
                {
                    groups.Add(new InventoryUnscannedGroupDto(group.SubscriptionId, group.ResourceGroup, LatestScan: null));
                }
                else if (newest.Scan.Status == InventoryScanStatus.Running
                    || (newest.Scan.Status == InventoryScanStatus.Completed && newest.InventoryRunId != runId))
                {
                    groups.Add(new InventoryUnscannedGroupDto(newest.Scan.SubscriptionId, newest.Scan.ResourceGroup, newest.Scan));
                }
            }
        }

        return new InventoryUnscannedGroupsDto(
            [.. groups.OrderBy(g => g.ResourceGroup, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.SubscriptionId)],
            MoreConfiguredThanChecked: moreThanChecked);
    }

    // The first LatestPerGroupMaxCount configured groups the scope sees, in configuration order.
    private async Task<(IReadOnlyList<InventoryGroupKey> Groups, bool MoreThanChecked)> VisibleConfiguredGroupsAsync(InventoryScope scope, CancellationToken cancellationToken)
    {
        var configured = trigger.ConfiguredGroups.Select(g => new InventoryGroupKey(g.SubscriptionId, g.ResourceGroupName)).ToList();
        if (scope.Kind == InventoryScopeKind.All)
        {
            return ([.. configured.Take(InventoryScan.LatestPerGroupMaxCount)], configured.Count > InventoryScan.LatestPerGroupMaxCount);
        }

        var visible = new List<InventoryGroupKey>();
        foreach (var chunk in configured.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            visible.AddRange(await environments.ListVisibleAmongAsync(scope, chunk, cancellationToken).ConfigureAwait(false));
            if (visible.Count > InventoryScan.LatestPerGroupMaxCount)
            {
                break;
            }
        }

        return ([.. visible.Take(InventoryScan.LatestPerGroupMaxCount)], visible.Count > InventoryScan.LatestPerGroupMaxCount);
    }

    // Azure resource group names ignore case, and so does the database collation the records were matched with.
    private static bool SameGroup(InventoryScanInRun scan, InventoryGroupKey group) =>
        scan.Scan.SubscriptionId == group.SubscriptionId && string.Equals(scan.Scan.ResourceGroup, group.ResourceGroup, StringComparison.OrdinalIgnoreCase);
}
