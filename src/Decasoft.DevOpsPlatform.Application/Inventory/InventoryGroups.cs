using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>The groups Inventory:ResourceGroups lists, validated and free of repeats when the host starts.</summary>
public sealed class InventoryConfiguredGroups(IReadOnlyList<ResourceGroupScope> groups)
{
    public IReadOnlyList<ResourceGroupScope> Groups { get; } = groups ?? throw new ArgumentNullException(nameof(groups));
}

/// <param name="MoreThanListed">More environments' groups exist than were read, so a group missing from the list may still be mapped.</param>
/// <param name="NotGroupNames">Environment rows left out because Azure never gives a group that name; the job reports them.</param>
public sealed record InventoryGroupList(IReadOnlyList<ResourceGroupScope> Groups, bool MoreThanListed, IReadOnlyList<string> NotGroupNames);

/// <summary>
/// What the inventory scans (DOP-86): every project environment's group and every configured one, each once by
/// <see cref="ResourceGroupNames"/>, read fresh on each call. No authorizer: the job and services that checked the user call it.
/// </summary>
public sealed class InventoryGroups(InventoryConfiguredGroups configured, IProjectEnvironmentRepository environments)
{
    public IReadOnlyList<ResourceGroupScope> Configured => configured.Groups;

    /// <summary>The configured groups first, in configuration order, then the environments' in key order.</summary>
    public async Task<InventoryGroupList> ListAsync(CancellationToken cancellationToken)
    {
        var mapped = await environments.ListGroupsAsync(cancellationToken).ConfigureAwait(false);
        var groups = new List<ResourceGroupScope>(configured.Groups);
        var notGroupNames = new List<string>();
        var seen = configured.Groups.Select(g => (g.SubscriptionId, ResourceGroupNames.KeyOf(g.ResourceGroupName))).ToHashSet();
        foreach (var group in mapped.Take(InventoryItem.GroupsMaxCount))
        {
            if (!seen.Add((group.SubscriptionId, ResourceGroupNames.KeyOf(group.ResourceGroup))))
            {
                continue;
            }

            try
            {
                groups.Add(ResourceGroupScope.Create(group.SubscriptionId, group.ResourceGroup));
            }
            catch (DomainException error) when (error.Kind == DomainErrorKind.Validation)
            {
                // Projects checks this rule, but the Environments table doesn't: one bad row must not fail every run. It can't hold rows.
                notGroupNames.Add(group.ResourceGroup);
            }
        }

        return new InventoryGroupList(groups, MoreThanListed: mapped.Count > InventoryItem.GroupsMaxCount, notGroupNames);
    }

    /// <summary>An existence check: true for an environment row the job can't scan too, and the job reports that row.</summary>
    public async Task<bool> AnyAsync(CancellationToken cancellationToken) =>
        configured.Groups.Count > 0 || await environments.AnyVisibleAsync(InventoryScope.All, cancellationToken).ConfigureAwait(false);
}
