using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Security;

namespace Decasoft.DevOpsPlatform.Application.Projects;

public sealed record SubscriptionDto(Guid SubscriptionId, string Name);

public sealed record ResourceGroupDto(Guid SubscriptionId, string Name);

/// <param name="MoreThanListed">Azure has more subscriptions or groups than the lists hold.</param>
public sealed record AzureScopesDto(IReadOnlyList<SubscriptionDto> Subscriptions, IReadOnlyList<ResourceGroupDto> ResourceGroups, bool MoreThanListed);

/// <summary>
/// The subscriptions and resource groups an Admin picks from when adding or changing an environment. A read
/// (<see cref="AppAction.ListAzureScopes"/>): the token's roles decide, and nothing reaches Azure before they do.
/// </summary>
public sealed class EnvironmentScopeChoices(IAzureScopeDirectory directory, IAuthorizer authorizer)
{
    public async Task<AzureScopesDto> ListAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ListAzureScopes);
        var scopes = await directory.ListAsync(cancellationToken).ConfigureAwait(false);
        return new AzureScopesDto(
            [.. scopes.Subscriptions.Take(IAzureScopeDirectory.MaxSubscriptions).Select(s => new SubscriptionDto(s.SubscriptionId, s.Name))],
            [.. scopes.ResourceGroups.Take(IAzureScopeDirectory.MaxResourceGroups).Select(g => new ResourceGroupDto(g.SubscriptionId, g.Name))],
            scopes.MoreThanListed
                || scopes.Subscriptions.Count > IAzureScopeDirectory.MaxSubscriptions
                || scopes.ResourceGroups.Count > IAzureScopeDirectory.MaxResourceGroups);
    }
}
