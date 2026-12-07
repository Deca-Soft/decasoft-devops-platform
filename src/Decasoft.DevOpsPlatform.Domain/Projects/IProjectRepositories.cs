using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Domain.Projects;

public interface IProjectRepository
{
    void Add(Project project);

    void Remove(Project project);

    Task<Project?> GetForUpdateAsync(int projectId, CancellationToken cancellationToken);

    Task<Project?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    /// <summary>Whether a project other than <paramref name="exceptProjectId"/> has this name by <see cref="Project.NameKeyOf"/>.</summary>
    Task<bool> AnyNamedAsync(string name, int exceptProjectId, CancellationToken cancellationToken);

    /// <summary>In name order; at most one more than <see cref="Project.ListMaxCount"/>, so the caller knows when the list is cut.</summary>
    Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>The projects <paramref name="memberObjectId"/> is a member of, in name order; at most one more than <see cref="Project.ListMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListForMemberAsync<TResult>(Guid memberObjectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Not scoped: the caller has already decided the reader may see the project, for example through a request it sees.</summary>
    Task<TResult?> GetAsync<TResult>(int projectId, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="projectIds"/> (at most <see cref="Project.ListMaxCount"/>) that exist, in id order. Not scoped:
    /// the caller has already decided the reader may see them.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListAmongAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<Project, TResult>> selector, CancellationToken cancellationToken);
}

public interface IProjectEnvironmentRepository
{
    void Add(ProjectEnvironment environment);

    void Remove(ProjectEnvironment environment);

    Task<ProjectEnvironment?> GetForUpdateAsync(int environmentId, CancellationToken cancellationToken);

    Task<ProjectEnvironment?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken);

    /// <summary>In project, name and id order; at most one more than <see cref="ProjectEnvironment.ListMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// The environments of <paramref name="projectIds"/> (at most <see cref="Project.ListMaxCount"/>), in project, name and id
    /// order; at most one more than <see cref="ProjectEnvironment.ListMaxCount"/>.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListInProjectsAsync<TResult>(IReadOnlyCollection<int> projectIds, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="environmentIds"/> (at most <see cref="Requests.ChangeRequest.ListMaxCount"/>) whose project
    /// <paramref name="scope"/> sees, in id order.
    /// </summary>
    Task<IReadOnlyList<TResult>> ListAmongAsync<TResult>(
        IReadOnlyCollection<int> environmentIds, Requests.RequestScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="groups"/> (at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>) that <paramref name="scope"/>
    /// sees, matched by <see cref="ResourceGroupNames"/> (ASCII case only), in the order given.
    /// </summary>
    Task<IReadOnlyList<InventoryGroupKey>> ListVisibleAmongAsync(InventoryScope scope, IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Those of <paramref name="groups"/> (at most <see cref="InventoryScan.LatestPerGroupMaxCount"/>) that environments of more
    /// than one project map, matched by <see cref="ResourceGroupNames"/>, in the order given. Not scoped: the caller decides
    /// who may read the project names.
    /// </summary>
    Task<IReadOnlyList<SharedGroup>> ListSharedAmongAsync(IReadOnlyCollection<InventoryGroupKey> groups, CancellationToken cancellationToken);

    /// <summary>
    /// Every (subscription, group) that environments map, once by <see cref="ResourceGroupNames"/>, in key then subscription
    /// order; at most one more than <see cref="InventoryItem.GroupsMaxCount"/>, so the caller knows when the list is cut.
    /// </summary>
    Task<IReadOnlyList<InventoryGroupKey>> ListGroupsAsync(CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="scope"/> sees any environment at all.</summary>
    Task<bool> AnyVisibleAsync(InventoryScope scope, CancellationToken cancellationToken);

    /// <summary>The environment when <paramref name="scope"/> sees it; null when it is missing or hidden alike.</summary>
    Task<TResult?> GetVisibleAsync<TResult>(int environmentId, InventoryScope scope, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken);

    /// <summary>Not scoped: the caller has already decided the reader may see the environment, for example through a request it sees.</summary>
    Task<TResult?> GetAsync<TResult>(int environmentId, Expression<Func<ProjectEnvironment, TResult>> selector, CancellationToken cancellationToken);
}

/// <summary>A resource group that environments of more than one project map (DOP-85).</summary>
/// <param name="Projects">
/// The first <see cref="ListedMaxCount"/> of those projects by name: one more than is ever named, so leaving out the project
/// being viewed still leaves <see cref="ProjectsMaxCount"/> to name.
/// </param>
/// <param name="MoreProjects">More projects map the group than are listed.</param>
public sealed record SharedGroup(InventoryGroupKey Group, IReadOnlyList<SharingProject> Projects, bool MoreProjects)
{
    /// <summary>The most project names a reader is shown.</summary>
    public const int ProjectsMaxCount = 5;

    public const int ListedMaxCount = ProjectsMaxCount + 1;
}

public sealed record SharingProject(int ProjectId, string Name);

public interface IProjectMemberRepository
{
    void Add(ProjectMember member);

    void Remove(ProjectMember member);

    Task<ProjectMember?> GetForUpdateAsync(int projectMemberId, CancellationToken cancellationToken);

    Task<ProjectMember?> GetForUpdateByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken);

    Task<int> CountInProjectAsync(int projectId, CancellationToken cancellationToken);

    Task<bool> IsMemberAsync(int projectId, Guid memberObjectId, CancellationToken cancellationToken);

    /// <summary>In project, object ID and id order; at most one more than <see cref="ProjectMember.ListMaxCount"/>.</summary>
    Task<IReadOnlyList<TResult>> ListAsync<TResult>(Expression<Func<ProjectMember, TResult>> selector, CancellationToken cancellationToken);
}
