using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence.Projects;

internal sealed class ProjectRepository(PlatformDbContext db) : IProjectRepository
{
    public void Add(Project project) => db.Set<Project>().Add(project);

    public void Remove(Project project) => db.Set<Project>().Remove(project);

    public Task<Project?> GetForUpdateAsync(int projectId, CancellationToken cancellationToken) =>
        db.Set<Project>().AsTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);

    public Task<Project?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<Project>().AsTracking().FirstOrDefaultAsync(p => p.CreationKey == creationKey, cancellationToken);

    public Task<bool> AnyNamedAsync(string name, int exceptProjectId, CancellationToken cancellationToken) =>
        db.Set<Project>().AnyAsync(p => p.NameKey == Project.NameKeyOf(name) && p.Id != exceptProjectId, cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<Project>()
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Take(Project.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

internal sealed class ProjectEnvironmentRepository(PlatformDbContext db) : IProjectEnvironmentRepository
{
    public void Add(ProjectEnvironment environment) => db.Set<ProjectEnvironment>().Add(environment);

    public void Remove(ProjectEnvironment environment) => db.Set<ProjectEnvironment>().Remove(environment);

    public Task<ProjectEnvironment?> GetForUpdateAsync(int environmentId, CancellationToken cancellationToken) =>
        db.Set<ProjectEnvironment>().AsTracking().FirstOrDefaultAsync(e => e.Id == environmentId, cancellationToken);

    public Task<ProjectEnvironment?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ProjectEnvironment>().AsTracking().FirstOrDefaultAsync(e => e.CreationKey == creationKey, cancellationToken);

    public Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken) =>
        db.Set<ProjectEnvironment>().CountAsync(e => e.ProjectId == projectId, cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ProjectEnvironment>()
            .OrderBy(e => e.ProjectId).ThenBy(e => e.Name).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount, nameof(groups));
        if (scope.Kind == InventoryScopeKind.All)
        {
            return [.. groups];
        }

        // One seek per pair on the unique (SubscriptionId, ResourceGroupKey) index, joined by UNION ALL, as the scans' latest-per-group read does.
        var visible = db.Set<ProjectEnvironment>().Visible(db, scope);
        IQueryable<VisiblePair>? matched = null;
        foreach (var group in groups)
        {
            var subscriptionId = group.SubscriptionId;
            var key = ResourceGroupNames.KeyOf(group.ResourceGroup);
            var one = visible.Where(e => e.SubscriptionId == subscriptionId && e.ResourceGroupKey == key)
                .Select(e => new VisiblePair { SubscriptionId = e.SubscriptionId, ResourceGroupKey = e.ResourceGroupKey });
            matched = matched is null ? one : matched.Concat(one);
        }

        if (matched is null)
        {
            return [];
        }

        var found = await matched
            .OrderBy(p => p.ResourceGroupKey).ThenBy(p => p.SubscriptionId)
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. groups.Where(g => found.Any(f => f.SubscriptionId == g.SubscriptionId && f.ResourceGroupKey == ResourceGroupNames.KeyOf(g.ResourceGroup)))];
    }

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) =>
        db.Set<ProjectEnvironment>().Visible(db, scope).AnyAsync(cancellationToken);

    private sealed class VisiblePair
    {
        public Guid SubscriptionId { get; init; }

        public string ResourceGroupKey { get; init; } = string.Empty;
    }
}

internal sealed class ProjectMemberRepository(PlatformDbContext db) : IProjectMemberRepository
{
    public void Add(ProjectMember member) => db.Set<ProjectMember>().Add(member);

    public void Remove(ProjectMember member) => db.Set<ProjectMember>().Remove(member);

    public Task<ProjectMember?> GetForUpdateAsync(int projectMemberId, CancellationToken cancellationToken) =>
        db.Set<ProjectMember>().AsTracking().FirstOrDefaultAsync(m => m.Id == projectMemberId, cancellationToken);

    public Task<ProjectMember?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        db.Set<ProjectMember>().AsTracking().FirstOrDefaultAsync(m => m.CreationKey == creationKey, cancellationToken);

    public Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken) =>
        db.Set<ProjectMember>().CountAsync(m => m.ProjectId == projectId, cancellationToken);

    public async Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectMember, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<ProjectMember>()
            .OrderBy(m => m.ProjectId).ThenBy(m => m.MemberObjectId).ThenBy(m => m.Id)
            .Take(ProjectMember.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
