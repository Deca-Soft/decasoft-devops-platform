using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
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

    // One seek per project on the (ProjectId, MemberObjectId) unique index.
    public async Task<IReadOnlyList<TResult>> ListForMemberAsync<TResult>(Guid memberObjectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return await db.Set<Project>()
            .Where(p => db.Set<ProjectMember>().Any(m => m.ProjectId == p.Id && m.MemberObjectId == memberObjectId))
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Take(Project.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<TResult?> GetAsync<TResult>(int projectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<Project>().Where(p => p.Id == projectId).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TResult>> ListAmongAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projectIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(projectIds.Count, Project.ListMaxCount, nameof(projectIds));
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var ids = projectIds.Distinct().ToList();
        return await db.Set<Project>()
            .Where(p => ids.Contains(p.Id))
            .OrderBy(p => p.Id)
            .Take(Project.ListMaxCount)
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

    public async Task<IReadOnlyList<TResult>> ListInProjectsAsync<TResult>(
        IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projectIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(projectIds.Count, Project.ListMaxCount, nameof(projectIds));
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        var ids = projectIds.Distinct().ToList();
        return await db.Set<ProjectEnvironment>()
            .Where(e => ids.Contains(e.ProjectId))
            .OrderBy(e => e.ProjectId).ThenBy(e => e.Name).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1)
            .Select(selector)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TResult>> ListAmongAsync<TResult>(
        IReadOnlyCollection<int> environmentIds, RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(environmentIds);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(environmentIds.Count, ChangeRequest.ListMaxCount, nameof(environmentIds));
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        if (scope.Kind == RequestScopeKind.None || environmentIds.Count == 0)
        {
            return [];
        }

        var ids = environmentIds.Distinct().ToList();
        var among = db.Set<ProjectEnvironment>().Where(e => ids.Contains(e.Id));
        if (scope.Kind == RequestScopeKind.Member)
        {
            var member = scope.MemberObjectId!.Value;
            among = among.Where(e => db.Set<ProjectMember>().Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == member));
        }

        return await among
            .OrderBy(e => e.Id)
            .Take(ChangeRequest.ListMaxCount)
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

        // One seek per pair on the (SubscriptionId, ResourceGroupKey) index, joined by UNION ALL, as the scans' latest-per-group read does.
        // A shared group matches once per project, so the pairs are made distinct before the cap.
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
            .Distinct()
            .OrderBy(p => p.ResourceGroupKey).ThenBy(p => p.SubscriptionId)
            .Take(InventoryScan.LatestPerGroupMaxCount)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. groups.Where(g => found.Any(f => f.SubscriptionId == g.SubscriptionId && f.ResourceGroupKey == ResourceGroupNames.KeyOf(g.ResourceGroup)))];
    }

    public async Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount, nameof(groups));

        // Per pair, the projects listed plus one to tell "more" apart, so the outer cap can never cut a pair short.
        const int perGroup = SharedGroup.ListedMaxCount + 1;
        var environments = db.Set<ProjectEnvironment>();
        var projects = db.Set<Project>();
        IQueryable<SharingRow>? rows = null;
        foreach (var (subscriptionId, key) in groups.Select(g => (g.SubscriptionId, ResourceGroupNames.KeyOf(g.ResourceGroup))).Distinct())
        {
            var one = environments
                .Where(e => e.SubscriptionId == subscriptionId && e.ResourceGroupKey == key)
                .Join(projects, e => e.ProjectId, p => p.Id, (e, p) => new SharingRow { SubscriptionId = e.SubscriptionId, ResourceGroupKey = e.ResourceGroupKey, ProjectId = p.Id, ProjectName = p.Name })
                .OrderBy(r => r.ProjectName).ThenBy(r => r.ProjectId)
                .Take(perGroup);
            rows = rows is null ? one : rows.Concat(one);
        }

        if (rows is null)
        {
            return [];
        }

        var found = await rows
            .OrderBy(r => r.ResourceGroupKey).ThenBy(r => r.SubscriptionId).ThenBy(r => r.ProjectName).ThenBy(r => r.ProjectId)
            .Take(InventoryScan.LatestPerGroupMaxCount * perGroup)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var byGroup = found.ToLookup(r => (r.SubscriptionId, r.ResourceGroupKey));
        return
        [
            .. groups
                .Select(g => (Group: g, Projects: byGroup[(g.SubscriptionId, ResourceGroupNames.KeyOf(g.ResourceGroup))].ToList()))
                .Where(g => g.Projects.Count > 1)
                .Select(g => new SharedGroup(
                    g.Group,
                    [.. g.Projects.Take(SharedGroup.ListedMaxCount).Select(r => new SharingProject(r.ProjectId, r.ProjectName))],
                    MoreProjects: g.Projects.Count > SharedGroup.ListedMaxCount)),
        ];
    }

    // Projects may spell a shared group in different case; any one spelling names it, since every later match is by key.
    public async Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken)
    {
        var groups = await db.Set<ProjectEnvironment>()
            .GroupBy(e => new { e.SubscriptionId, e.ResourceGroupKey })
            .Select(g => new { g.Key.SubscriptionId, g.Key.ResourceGroupKey, ResourceGroup = g.Min(e => e.ResourceGroup) })
            .OrderBy(g => g.ResourceGroupKey).ThenBy(g => g.SubscriptionId)
            .Take(InventoryItem.GroupsMaxCount + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return [.. groups.Select(g => new InventoryGroupKey(g.SubscriptionId, g.ResourceGroup!))];
    }

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) =>
        db.Set<ProjectEnvironment>().Visible(db, scope).AnyAsync(cancellationToken);

    public Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<ProjectEnvironment>().Visible(db, scope).Where(e => e.Id == environmentId).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    public Task<TResult?> GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
    {
        ReadSelectorGuard.EnsureNoEntity(db.Model, selector);
        return db.Set<ProjectEnvironment>().Where(e => e.Id == environmentId).Select(selector).FirstOrDefaultAsync(cancellationToken);
    }

    private sealed class VisiblePair
    {
        public Guid SubscriptionId { get; init; }

        public string ResourceGroupKey { get; init; } = string.Empty;
    }

    private sealed class SharingRow
    {
        public Guid SubscriptionId { get; init; }

        public string ResourceGroupKey { get; init; } = string.Empty;

        public int ProjectId { get; init; }

        public string ProjectName { get; init; } = string.Empty;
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

    public Task<bool> IsMemberAsync(int projectId, Guid memberObjectId, CancellationToken cancellationToken) =>
        db.Set<ProjectMember>().AnyAsync(m => m.ProjectId == projectId && m.MemberObjectId == memberObjectId, cancellationToken);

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
