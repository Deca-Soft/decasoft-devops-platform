namespace Decasoft.DevOpsPlatform.Application.Azure;

/// <summary>
/// The subscriptions and resource groups the platform's read-only identity can see, for an Admin mapping an environment.
/// Implemented in Infrastructure.Azure over Resource Graph.
/// </summary>
public interface IAzureScopeDirectory
{
    public const int MaxSubscriptions = 100;
    public const int MaxResourceGroups = 1000;

    /// <returns>At most <see cref="MaxSubscriptions"/> subscriptions and <see cref="MaxResourceGroups"/> groups, each ordered by name, then ID.</returns>
    Task<AzureScopeList> ListAsync(CancellationToken cancellationToken);
}

/// <summary>Names come from Azure: untrusted text, shown as plain text only.</summary>
public sealed record AzureSubscription(Guid SubscriptionId, string Name);

/// <summary>Names come from Azure: untrusted text, shown as plain text only.</summary>
public sealed record AzureResourceGroup(Guid SubscriptionId, string Name);

/// <param name="MoreThanListed">Either list reached its cap, or Azure had more than the reads looked at.</param>
public sealed record AzureScopeList(IReadOnlyList<AzureSubscription> Subscriptions, IReadOnlyList<AzureResourceGroup> ResourceGroups, bool MoreThanListed);
