using System.Linq.Expressions;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

/// <param name="Visible">False for an environment that exists outside the scope: the caller answers as for one that doesn't exist.</param>
public sealed record ScopedEnvironment(
    string ProjectKey, string Name, Projects.EnvironmentKind Kind, Guid SubscriptionId, string ResourceGroupKey, bool Visible, int EnvironmentId, int ProjectId, bool IsProduction);

/// <summary>A visible environment that maps a group: where a resource of that group belongs.</summary>
public sealed record GroupPlacement(Guid SubscriptionId, string ResourceGroupKey, string ProjectKey, string EnvironmentName);

/// <summary>
/// The agent's inventory reads (docs/23 §4.2, §5) over the SQL copy, with the same visibility rules as the inventory page:
/// the scope comes from the Application service, never from the tool's input.
/// </summary>
public interface IInventoryToolReads
{
    /// <returns>Null when no project with that key has an environment of that name.</returns>
    Task<ScopedEnvironment?> FindEnvironmentAsync(string projectKey, string environment, InventoryScope scope, CancellationToken cancellationToken);

    /// <summary>The rows of one group after <paramref name="afterId"/>, in Id order, at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListInGroupAsync<TResult>(
        Guid subscriptionId, string resourceGroupKey, string? type, string? nameContains, int afterId, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken);

    /// <returns>Whether a row with that Id exists at all, and the row when <paramref name="scope"/> sees it.</returns>
    Task<(bool Exists, TResult? Row)> GetAsync<TResult>(int itemId, InventoryScope scope, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The rows <paramref name="scope"/> sees named one of <paramref name="names"/>, in name and Id order, at most <paramref name="maxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListNamedAsync<TResult>(
        IReadOnlyCollection<string> names, InventoryScope scope, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The environments <paramref name="scope"/> sees that map one of <paramref name="groups"/>, in project key, name and Id order.</summary>
    Task<IReadOnlyList<GroupPlacement>> ListPlacementsAsync(IReadOnlyCollection<InventoryGroupKey> groups, InventoryScope scope, CancellationToken cancellationToken);
}
