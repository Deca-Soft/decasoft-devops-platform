using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <param name="IsConfigured">Some group is inventoried: an environment maps it or Inventory:ResourceGroups lists it.</param>
/// <param name="CanRequest">Whether the current user may ask for a scan; the request is checked again when made.</param>
public sealed record InventoryScanAccess(bool IsConfigured, bool CanRequest);

/// <param name="LatestRunId">The newest run's id, finished or not; 0 before the first run.</param>
/// <param name="Groups">The inventoried groups the user sees, at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>, in the order the sync scans them.</param>
/// <param name="MoreThanChecked">More groups are visible than were checked.</param>
public sealed record InventoryScanProgressDto(int LatestRunId, IReadOnlyList<InventoryGroupProgressDto> Groups, bool MoreThanChecked);

/// <summary>A group and its newest record; the three record fields are null while the group has none.</summary>
public sealed record InventoryGroupProgressDto(Guid SubscriptionId, string ResourceGroup, int? InventoryRunId, DateTimeOffset? StartedAtUtc, InventoryScanStatus? Status);

/// <summary>
/// "Scan now", and which inventoried groups the scans missed, for the current user. Pages reach the sync trigger only
/// through here.
/// </summary>
public sealed class InventoryScanRequests(
    IInventorySyncTrigger trigger,
    InventoryGroups inventoried,
    IInventoryScanRepository scans,
    IInventoryRunRepository runs,
    IProjectEnvironmentRepository environments,
    IAuthorizer authorizer,
    IActionGuard guard,
    IVisibleScopeResolver visibility)
{
    public async Task<InventoryScanAccess> GetAccessAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return new InventoryScanAccess(
            await inventoried.AnyAsync(cancellationToken).ConfigureAwait(false), authorizer.IsAllowed(AppAction.RequestInventoryScan));
    }

    public async Task RequestScanAsync(CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.RequestInventoryScan, cancellationToken).ConfigureAwait(false);
        trigger.RequestScan();
    }

    /// <summary>
    /// Inventoried groups the user sees with no record, or whose newest is from the latest finished run or before and isn't
    /// that run's Completed scan; Failed is left to the failed line. In group, then subscription order.
    /// </summary>
    public async Task<InventoryUnscannedGroupsDto> ListUnscannedGroupsAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var (checkedGroups, moreThanChecked) = await VisibleInventoriedGroupsAsync(visibility.Resolve(), cancellationToken).ConfigureAwait(false);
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
            [.. groups.OrderBy(g => g.ResourceGroup, ResourceGroupNames.Comparer).ThenBy(g => g.SubscriptionId)],
            MoreConfiguredThanChecked: moreThanChecked);
    }

    /// <summary>The newest run's id, finished or not; 0 before the first run. A run that starts later gets a higher one.</summary>
    public async Task<int> GetLatestRunIdAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        return await runs.GetLatestIdAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// What a page waits on after Scan now when no run end reaches it, such as a run in another process: the newest run's
    /// id, and each inventoried group the user sees with its newest record.
    /// </summary>
    public async Task<InventoryScanProgressDto> GetScanProgressAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadInventory);
        var (checkedGroups, moreThanChecked) = await VisibleInventoriedGroupsAsync(visibility.Resolve(), cancellationToken).ConfigureAwait(false);
        var latestRunId = await runs.GetLatestIdAsync(cancellationToken).ConfigureAwait(false);
        if (checkedGroups.Count == 0)
        {
            return new InventoryScanProgressDto(latestRunId, [], moreThanChecked);
        }

        var latest = await scans.ListLatestInGroupsAsync(checkedGroups, InventoryProjections.ScanInRun, cancellationToken).ConfigureAwait(false);
        return new InventoryScanProgressDto(
            latestRunId,
            [
                .. checkedGroups.Select(group => latest.FirstOrDefault(s => SameGroup(s, group)) is { } newest
                    ? new InventoryGroupProgressDto(group.SubscriptionId, group.ResourceGroup, newest.InventoryRunId, newest.Scan.StartedAtUtc, newest.Scan.Status)
                    : new InventoryGroupProgressDto(group.SubscriptionId, group.ResourceGroup, InventoryRunId: null, StartedAtUtc: null, Status: null)),
            ],
            moreThanChecked);
    }

    // The first LatestPerGroupMaxCount inventoried groups the scope sees, in the order the sync scans them.
    private async Task<(IReadOnlyList<InventoryGroupKey> Groups, bool MoreThanChecked)> VisibleInventoriedGroupsAsync(InventoryScope scope, CancellationToken cancellationToken)
    {
        var groups = (await inventoried.ListAsync(cancellationToken).ConfigureAwait(false)).Groups
            .Select(g => new InventoryGroupKey(g.SubscriptionId, g.ResourceGroupName)).ToList();
        if (scope.Kind == InventoryScopeKind.All)
        {
            return ([.. groups.Take(InventoryScan.LatestPerGroupMaxCount)], groups.Count > InventoryScan.LatestPerGroupMaxCount);
        }

        var visible = new List<InventoryGroupKey>();
        foreach (var chunk in groups.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            visible.AddRange(await environments.ListVisibleAmongAsync(scope, chunk, cancellationToken).ConfigureAwait(false));
            if (visible.Count > InventoryScan.LatestPerGroupMaxCount)
            {
                break;
            }
        }

        return ([.. visible.Take(InventoryScan.LatestPerGroupMaxCount)], visible.Count > InventoryScan.LatestPerGroupMaxCount);
    }

    private static bool SameGroup(InventoryScanInRun scan, InventoryGroupKey group) =>
        scan.Scan.SubscriptionId == group.SubscriptionId && ResourceGroupNames.Same(scan.Scan.ResourceGroup, group.ResourceGroup);
}
