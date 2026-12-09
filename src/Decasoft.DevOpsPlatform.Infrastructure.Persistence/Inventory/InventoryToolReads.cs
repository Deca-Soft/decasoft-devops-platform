using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence.Projects;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Inventory;

internal sealed class InventoryToolReads(PlatformDbContext db) : IInventoryToolReads
{
    private const int PlacementsMaxCount = 1000;

    // The tools ask for at most 201 rows (a compare side; a page asks 51) and 61 named rows; more is a bug of the caller.
    private const int ReadMaxCount = 201;

    public async Task<ScopedEnvironment?> FindEnvironmentAsync(string projectKey, string environment, InventoryScope scope, CancellationToken cancellationToken)
    {
        var visible = db.Set<ProjectEnvironment>().Visible(db, scope).Select(e => e.Id);
        return await db.Set<ProjectEnvironment>()
            .AsNoTracking()
            .Join(db.Set<Project>(), e => e.ProjectId, p => p.Id, (e, p) => new { Environment = e, p.Key })
            .Where(x => x.Key == projectKey && x.Environment.Name == environment)
            .OrderBy(x => x.Environment.Id)
            .Select(x => new ScopedEnvironment(
                x.Key, x.Environment.Name, x.Environment.Kind, x.Environment.SubscriptionId, x.Environment.ResourceGroupKey, visible.Contains(x.Environment.Id), x.Environment.Id, x.Environment.ProjectId, x.Environment.IsProduction))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListInGroupAsync<TResult>(
        Guid subscriptionId, string resourceGroupKey, string? type, string? nameContains, int afterId, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var query = db.Set<InventoryItem>().AsNoTracking().Where(i => i.SubscriptionId == subscriptionId && i.ResourceGroupKey == resourceGroupKey && i.Id > afterId);
        if (type is not null)
        {
            query = query.Where(i => i.Type == type);
        }

        if (nameContains is not null)
        {
            query = query.Where(i => i.Name.Contains(nameContains));
        }

        return await query.OrderBy(i => i.Id).Take(Math.Clamp(maxCount, 1, ReadMaxCount)).Select(selector).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<(bool Exists, TResult? Row)> GetAsync<TResult>(int itemId, InventoryScope scope, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var rows = await db.Set<InventoryItem>().AsNoTracking().Where(i => i.Id == itemId).Visible(db, scope).Select(selector).Take(1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count == 1 ? (true, rows[0]) : (await db.Set<InventoryItem>().AnyAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false), default);
    }

    public async Task<IReadOnlyList<TResult>> ListNamedAsync<TResult>(
        IReadOnlyCollection<string> names, InventoryScope scope, int maxCount, Expression<Func<InventoryItem, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<InventoryItem>()
            .AsNoTracking()
            .Where(i => names.Contains(i.Name))
            .Visible(db, scope)
            .OrderBy(i => i.Name).ThenBy(i => i.Id)
            .Take(Math.Clamp(maxCount, 1, ReadMaxCount))
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GroupPlacement>> ListPlacementsAsync(IReadOnlyCollection<InventoryGroupKey> groups, InventoryScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var keys = groups.Select(g => ResourceGroupNames.KeyOf(g.ResourceGroup)).Distinct(StringComparer.Ordinal).ToList();
        var placements = await db.Set<ProjectEnvironment>()
            .AsNoTracking()
            .Where(e => keys.Contains(e.ResourceGroupKey))
            .Visible(db, scope)
            .Join(db.Set<Project>(), e => e.ProjectId, p => p.Id, (e, p) => new { e.Id, e.SubscriptionId, e.ResourceGroupKey, p.Key, e.Name })
            .OrderBy(x => x.Key).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Take(PlacementsMaxCount)
            .Select(x => new GroupPlacement(x.SubscriptionId, x.ResourceGroupKey, x.Key, x.Name))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var wanted = groups.Select(g => (g.SubscriptionId, ResourceGroupNames.KeyOf(g.ResourceGroup))).ToHashSet();
        return [.. placements.Where(p => wanted.Contains((p.SubscriptionId, p.ResourceGroupKey)))];
    }
}
