using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Decasoft.DevOpsPlatform.WebTests;

/// <summary>
/// Projects, environments and members as the SQL repositories keep them: ids as IDENTITY gives them, the unique indexes
/// refused as a duplicate key, group names compared by <see cref="ResourceGroupNames"/> like the database's key columns.
/// </summary>
internal sealed class InMemoryProjects : IProjectRepository, IProjectEnvironmentRepository, IProjectMemberRepository
{
    private readonly Lock _lock = new();
    private readonly List<Project> _projects = [];
    private readonly List<ProjectEnvironment> _environments = [];
    private readonly List<ProjectMember> _members = [];
    private int _nextId = 1;
    private int _reads;

    /// <summary>Every repository call made through the interfaces, seeding excluded: what a refused call must not reach.</summary>
    public int Reads => Volatile.Read(ref _reads);

    public IReadOnlyList<Project> Projects => _projects;

    public IReadOnlyList<ProjectEnvironment> Environments => _environments;

    public IReadOnlyList<ProjectMember> Members => _members;

    /// <summary>A project with one environment per group, named after the group.</summary>
    public Project Seed(string key, params InventoryGroupKey[] groups)
    {
        var project = Project.Create(Guid.NewGuid(), key, key);
        Insert(project);
        foreach (var group in groups)
        {
            Insert(project.AddEnvironment(project.Version, Guid.NewGuid(), group.ResourceGroup, group.SubscriptionId, group.ResourceGroup, EnvironmentKind.Prod, true));
        }

        return project;
    }

    public ProjectEnvironment AddEnvironment(Project project, string name, Guid subscriptionId, string resourceGroup, EnvironmentKind kind, bool isProduction)
    {
        ArgumentNullException.ThrowIfNull(project);
        var environment = project.AddEnvironment(project.Version, Guid.NewGuid(), name, subscriptionId, resourceGroup, kind, isProduction);
        Insert(environment);
        return environment;
    }

    public ProjectMember AddMember(Project project, Guid memberObjectId, string? displayName = null, string? email = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var member = project.AddMember(project.Version, Guid.NewGuid(), memberObjectId, displayName, email);
        Insert(member);
        return member;
    }

    public void RemoveMembers(Guid memberObjectId)
    {
        lock (_lock)
        {
            _members.RemoveAll(m => m.MemberObjectId == memberObjectId);
        }
    }

    public void RemoveEnvironments()
    {
        lock (_lock)
        {
            _environments.Clear();
        }
    }

    public void ReplaceRepositories(IServiceCollection services)
    {
        services.RemoveAll<IProjectRepository>();
        services.RemoveAll<IProjectEnvironmentRepository>();
        services.RemoveAll<IProjectMemberRepository>();
        services.RemoveAll<IChangeRequestRepository>();
        services.AddSingleton<IProjectRepository>(this);
        services.AddSingleton<IProjectEnvironmentRepository>(this);
        services.AddSingleton<IProjectMemberRepository>(this);
        services.AddSingleton<IChangeRequestRepository>(new NoChangeRequests(this));
    }

    public bool Sees(InventoryScope scope, Guid subscriptionId, string resourceGroup)
    {
        lock (_lock)
        {
            return scope.Kind switch
            {
                InventoryScopeKind.All => true,
                InventoryScopeKind.Mapped => _environments.Any(e => SameGroup(e, subscriptionId, resourceGroup)),
                InventoryScopeKind.Member => _environments.Any(e => SameGroup(e, subscriptionId, resourceGroup) && IsMember(scope, e.ProjectId)),
                _ => false,
            };
        }
    }

    public void Add(Project project)
    {
        Interlocked.Increment(ref _reads);
        Insert(project);
    }

    private void Insert(Project project)
    {
        lock (_lock)
        {
            if (_projects.Any(p => p.CreationKey == project.CreationKey || p.Key == project.Key || p.NameKey == project.NameKey))
            {
                throw Duplicate();
            }

            SetId(project);
            _projects.Add(project);
        }
    }

    public void Remove(Project project)
    {
        Interlocked.Increment(ref _reads);
        lock (_lock)
        {
            _projects.Remove(project);
        }
    }

    public void Add(ProjectEnvironment environment)
    {
        Interlocked.Increment(ref _reads);
        Insert(environment);
    }

    private void Insert(ProjectEnvironment environment)
    {
        lock (_lock)
        {
            if (_environments.Any(e => e.CreationKey == environment.CreationKey
                || (e.ProjectId == environment.ProjectId && SameGroup(e, environment.SubscriptionId, environment.ResourceGroup))))
            {
                throw Duplicate();
            }

            SetId(environment);
            _environments.Add(environment);
        }
    }

    public void Remove(ProjectEnvironment environment)
    {
        Interlocked.Increment(ref _reads);
        lock (_lock)
        {
            _environments.Remove(environment);
        }
    }

    public void Add(ProjectMember member)
    {
        Interlocked.Increment(ref _reads);
        Insert(member);
    }

    private void Insert(ProjectMember member)
    {
        lock (_lock)
        {
            if (_members.Any(m => m.CreationKey == member.CreationKey || (m.ProjectId == member.ProjectId && m.MemberObjectId == member.MemberObjectId)))
            {
                throw Duplicate();
            }

            SetId(member);
            _members.Add(member);
        }
    }

    public void Remove(ProjectMember member)
    {
        Interlocked.Increment(ref _reads);
        lock (_lock)
        {
            _members.Remove(member);
        }
    }

    public Task<Project?> GetForUpdateAsync(int projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _projects.FirstOrDefault(p => p.Id == projectId)));

    Task<Project?> IProjectRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _projects.FirstOrDefault(p => p.CreationKey == creationKey)));

    public Task<bool> AnyNamedAsync(string name, int exceptProjectId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _projects.Any(p => p.NameKey == Project.NameKeyOf(name) && p.Id != exceptProjectId)));

    public Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)
            .Take(Project.ListMaxCount + 1).AsQueryable().Select(selector).ToList()));

    public Task<IReadOnlyList<TResult>> ListForMemberAsync<TResult>(Guid memberObjectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _projects
            .Where(p => _members.Any(m => m.ProjectId == p.Id && m.MemberObjectId == memberObjectId))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)
            .Take(Project.ListMaxCount + 1).AsQueryable().Select(selector).ToList()));

    Task<TResult?> IProjectRepository.GetAsync<TResult>(int projectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) where TResult : default =>
        Task.FromResult(Locked(() => _projects.Where(p => p.Id == projectId).AsQueryable().Select(selector).FirstOrDefault()));

    Task<TResult?> IProjectEnvironmentRepository.GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken)
        where TResult : default =>
        Task.FromResult(Locked(() => _environments.Where(e => e.Id == environmentId).AsQueryable().Select(selector).FirstOrDefault()));

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateAsync(int environmentId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _environments.FirstOrDefault(e => e.Id == environmentId)));

    Task<ProjectEnvironment?> IProjectEnvironmentRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _environments.FirstOrDefault(e => e.CreationKey == creationKey)));

    Task<int> IProjectEnvironmentRepository.CountInProjectAsync(int projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _environments.Count(e => e.ProjectId == projectId)));

    public Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _environments.OrderBy(e => e.ProjectId).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1).AsQueryable().Select(selector).ToList()));

    Task<IReadOnlyList<TResult>> IProjectRepository.ListAmongAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _projects.Where(p => projectIds.Contains(p.Id)).OrderBy(p => p.Id)
            .Take(Project.ListMaxCount).AsQueryable().Select(selector).ToList()));

    public Task<IReadOnlyList<TResult>> ListInProjectsAsync<TResult>(
        IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _environments.Where(e => projectIds.Contains(e.ProjectId))
            .OrderBy(e => e.ProjectId).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Id)
            .Take(ProjectEnvironment.ListMaxCount + 1).AsQueryable().Select(selector).ToList()));

    Task<IReadOnlyList<TResult>> IProjectEnvironmentRepository.ListAmongAsync<TResult>(
        IReadOnlyCollection<int> environmentIds, RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _environments
            .Where(e => environmentIds.Contains(e.Id) && scope.Kind switch
            {
                RequestScopeKind.All => true,
                RequestScopeKind.Member => _members.Any(m => m.ProjectId == e.ProjectId && m.MemberObjectId == scope.MemberObjectId),
                _ => false,
            })
            .OrderBy(e => e.Id).Take(ChangeRequest.ListMaxCount).AsQueryable().Select(selector).ToList()));

    public Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        Interlocked.Increment(ref _reads);
        return Task.FromResult<IReadOnlyList<InventoryGroupKey>>([.. groups.Where(g => Sees(scope, g.SubscriptionId, g.ResourceGroup))]);
    }

    public Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(groups.Count, InventoryScan.LatestPerGroupMaxCount);
        return Task.FromResult(Locked<IReadOnlyList<SharedGroup>>(() =>
        [
            .. groups
                .Select(g => (Group: g, Projects: _environments.Where(e => SameGroup(e, g.SubscriptionId, g.ResourceGroup))
                    .Join(_projects, e => e.ProjectId, p => p.Id, (_, p) => p)
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id)
                    .ToList()))
                .Where(g => g.Projects.Count > 1)
                .Select(g => new SharedGroup(
                    g.Group,
                    [.. g.Projects.Take(SharedGroup.ListedMaxCount).Select(p => new SharingProject(p.Id, p.Name))],
                    MoreProjects: g.Projects.Count > SharedGroup.ListedMaxCount)),
        ]));
    }

    public Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => scope.Kind switch
        {
            InventoryScopeKind.All or InventoryScopeKind.Mapped => _environments.Count > 0,
            InventoryScopeKind.Member => _environments.Any(e => IsMember(scope, e.ProjectId)),
            _ => false,
        }));

    public Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _environments
            .Where(e => e.Id == environmentId && scope.Kind switch
            {
                InventoryScopeKind.All or InventoryScopeKind.Mapped => true,
                InventoryScopeKind.Member => IsMember(scope, e.ProjectId),
                _ => false,
            })
            .AsQueryable().Select(selector).FirstOrDefault()));

    public Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Locked<IReadOnlyList<InventoryGroupKey>>(() =>
        [
            .. _environments
                .GroupBy(e => (e.SubscriptionId, e.ResourceGroupKey))
                .OrderBy(g => g.Key.ResourceGroupKey, StringComparer.Ordinal).ThenBy(g => g.Key.SubscriptionId)
                .Take(InventoryItem.GroupsMaxCount + 1)
                .Select(g => new InventoryGroupKey(g.Key.SubscriptionId, g.First().ResourceGroup)),
        ]));

    Task<ProjectMember?> IProjectMemberRepository.GetForUpdateAsync(int projectMemberId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _members.FirstOrDefault(m => m.Id == projectMemberId)));

    Task<ProjectMember?> IProjectMemberRepository.GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _members.FirstOrDefault(m => m.CreationKey == creationKey)));

    public Task<bool> IsMemberAsync(int projectId, Guid memberObjectId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _members.Any(m => m.ProjectId == projectId && m.MemberObjectId == memberObjectId)));

    Task<int> IProjectMemberRepository.CountInProjectAsync(int projectId, CancellationToken cancellationToken) =>
        Task.FromResult(Locked(() => _members.Count(m => m.ProjectId == projectId)));

    public Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectMember, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>(Locked(() => _members.OrderBy(m => m.ProjectId).ThenBy(m => m.MemberObjectId).ThenBy(m => m.Id)
            .Take(ProjectMember.ListMaxCount + 1).AsQueryable().Select(selector).ToList()));

    private bool IsMember(InventoryScope scope, int projectId) =>
        _members.Any(m => m.ProjectId == projectId && m.MemberObjectId == scope.MemberObjectId);

    private static bool SameGroup(ProjectEnvironment environment, Guid subscriptionId, string resourceGroup) =>
        environment.SubscriptionId == subscriptionId && ResourceGroupNames.Same(environment.ResourceGroup, resourceGroup);

    private T Locked<T>(Func<T> read)
    {
        Interlocked.Increment(ref _reads);
        lock (_lock)
        {
            return read();
        }
    }

    private void SetId(AuditableEntity entity) =>
        typeof(AuditableEntity).GetProperty(nameof(AuditableEntity.Id))!.SetValue(entity, _nextId++);

    private static DomainException Duplicate() => new(PersistenceErrorCodes.DuplicateKey, DomainErrorKind.Conflict, "The row already exists.");

    // The pages these hosts serve create no change requests yet, so an environment never has any. Calls count as reads.
    private sealed class NoChangeRequests(InMemoryProjects owner) : IChangeRequestRepository
    {
        public Task<bool> AnyInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => owner.Locked(() => Task.FromResult(false));

        public Task<bool> AnyOpenInEnvironmentAsync(int environmentId, CancellationToken cancellationToken) => owner.Locked(() => Task.FromResult(false));

        public void Add(ChangeRequest request) => Unsupported<bool>();

        public Task<ChangeRequest?> GetForUpdateAsync(int changeRequestId, CancellationToken cancellationToken) => Unsupported<Task<ChangeRequest?>>();

        public Task<ChangeRequest?> GetForUpdateWithVersionsAsync(int changeRequestId, CancellationToken cancellationToken) => Unsupported<Task<ChangeRequest?>>();

        public Task<ChangeRequest?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => Unsupported<Task<ChangeRequest?>>();

        public Task<TResult?> GetAsync<TResult>(int changeRequestId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<TResult?>>();

        public Task<TResult?> GetVisibleAsync<TResult>(int changeRequestId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<TResult?>>();

        public Task<IReadOnlyList<TResult>> ListVisibleAmongAsync<TResult>(IReadOnlyCollection<int> changeRequestIds, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        public Task<IReadOnlyList<TResult>> ListRequestedByAsync<TResult>(int requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        public Task<IReadOnlyList<TResult>> ListAwaitingDecisionAsync<TResult>(int approverUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        public Task<IReadOnlyList<TResult>> ListInStatusAsync<TResult>(ChangeRequestStatus status, int? requesterUserId, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        public Task<IReadOnlyList<TResult>> ListInStatusByLastChangeAsync<TResult>(ChangeRequestStatus status, RequestScope scope, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        public Task<bool> AnyOpenOnStackAsync(int environmentId, string stackKey, CancellationToken cancellationToken) => Unsupported<Task<bool>>();

        public Task<bool> AnyRunOnStackAfterAsync(int environmentId, string stackKey, int exceptChangeRequestId, DateTimeOffset afterUtc, CancellationToken cancellationToken) =>
            Unsupported<Task<bool>>();

        public Task<ChangeRequest?> GetForUpdateWithRunsAsync(int changeRequestId, CancellationToken cancellationToken) => Unsupported<Task<ChangeRequest?>>();

        public Task<IReadOnlyList<TResult>> ListByProjectAsync<TResult>(int projectId, Expression<Func<ChangeRequest, TResult>> selector, CancellationToken cancellationToken) =>
            Unsupported<Task<IReadOnlyList<TResult>>>();

        private T Unsupported<T>() => owner.Locked<T>(() => throw new NotSupportedException());
    }
}
