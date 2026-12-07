using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>The groups Inventory:ResourceGroups lists, validated and free of repeats when the host starts.</summary>
public sealed class InventoryConfiguredGroups(IReadOnlyList<ResourceGroupScope> groups)
{
    public IReadOnlyList<ResourceGroupScope> Groups { get; } = groups ?? throw new ArgumentNullException(nameof(groups));
}

/// <param name="MoreThanListed">More environments' groups exist than were read, so a group missing from the list may still be mapped.</param>
public sealed record InventoryGroupList(IReadOnlyList<ResourceGroupScope> Groups, bool MoreThanListed);

/// <summary>
/// What the inventory scans (DOP-86): every project environment's group and every configured one, each once by
/// <see cref="ResourceGroupNames"/>, read fresh on each call. No authorizer: the job and services that checked the user call it.
/// </summary>
public sealed partial class InventoryGroups(InventoryConfiguredGroups configured, IProjectEnvironmentRepository environments, ILogger<InventoryGroups> logger)
{
    public IReadOnlyList<ResourceGroupScope> Configured => configured.Groups;

    /// <summary>The configured groups first, in configuration order, then the environments' in key order.</summary>
    public async Task<InventoryGroupList> ListAsync(CancellationToken cancellationToken)
    {
        var mapped = await environments.ListGroupsAsync(cancellationToken).ConfigureAwait(false);
        var groups = new List<ResourceGroupScope>(configured.Groups);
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
                LogNotAGroupName(logger, group.ResourceGroup);
            }
        }

        return new InventoryGroupList(groups, MoreThanListed: mapped.Count > InventoryItem.GroupsMaxCount);
    }

    public async Task<bool> AnyAsync(CancellationToken cancellationToken) =>
        configured.Groups.Count > 0 || (await ListAsync(cancellationToken).ConfigureAwait(false)).Groups.Count > 0;

    [LoggerMessage(Level = LogLevel.Warning, Message = "An environment maps {ResourceGroup}, which isn't a valid Azure resource group name; the inventory doesn't scan it.")]
    private static partial void LogNotAGroupName(ILogger logger, string resourceGroup);
}
