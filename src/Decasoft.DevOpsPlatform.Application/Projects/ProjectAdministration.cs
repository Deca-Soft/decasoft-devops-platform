using System.Linq.Expressions;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Projects;

public sealed record ProjectDto(int ProjectId, int Version, string Key, string Name);

/// <param name="Scanned">The sync has completed a scan of the group since it last joined the inventory.</param>
/// <param name="Sharing">Set when other projects map the same group; names those other projects.</param>
public sealed record ProjectEnvironmentDto(
    int EnvironmentId,
    int Version,
    int ProjectId,
    string Name,
    Guid SubscriptionId,
    string ResourceGroup,
    EnvironmentKind Kind,
    bool IsProduction,
    bool Scanned = false,
    SharedGroupDto? Sharing = null);

public sealed record ProjectMemberDto(int ProjectMemberId, int Version, int ProjectId, Guid MemberObjectId, string? DisplayName, string? Email);

/// <summary>A configured resource group that no environment maps: only an Admin sees its inventory.</summary>
public sealed record UnmappedGroupDto(Guid SubscriptionId, string ResourceGroup);

/// <param name="MoreThanListed">The projects, environments or members reached their cap.</param>
/// <param name="MoreUnmappedThanListed">The unmapped groups reached their cap.</param>
public sealed record ProjectsOverviewDto(
    IReadOnlyList<ProjectDto> Projects,
    IReadOnlyList<ProjectEnvironmentDto> Environments,
    IReadOnlyList<ProjectMemberDto> Members,
    IReadOnlyList<UnmappedGroupDto> UnmappedGroups,
    bool MoreThanListed,
    bool MoreUnmappedThanListed);

/// <param name="CommandKey">Created by the page once per click: a retry of the same command does nothing twice.</param>
public sealed record CreateProjectCommand(Guid CommandKey, string Key, string Name);

public sealed record RenameProjectCommand(Guid CommandKey, int ProjectId, int ExpectedVersion, string Name);

public sealed record DeleteProjectCommand(Guid CommandKey, int ProjectId, int ExpectedVersion);

public sealed record AddEnvironmentCommand(Guid CommandKey, int ProjectId, int ExpectedProjectVersion, string Name, Guid SubscriptionId, string ResourceGroup, EnvironmentKind Kind, bool IsProduction);

public sealed record ChangeEnvironmentCommand(Guid CommandKey, int EnvironmentId, int ExpectedVersion, string Name, Guid SubscriptionId, string ResourceGroup, EnvironmentKind Kind, bool IsProduction);

public sealed record RemoveEnvironmentCommand(Guid CommandKey, int EnvironmentId, int ExpectedVersion);

/// <param name="DisplayName">The name of the person picked from the directory; null when the object ID was pasted.</param>
/// <param name="Email">The email of the person picked from the directory; null when the object ID was pasted.</param>
public sealed record AddMemberCommand(Guid CommandKey, int ProjectId, int ExpectedProjectVersion, Guid MemberObjectId, string? DisplayName = null, string? Email = null);

public sealed record RemoveMemberCommand(Guid CommandKey, int ProjectMemberId, int ExpectedVersion);

/// <summary>
/// The Admin's projects, environments and members. Every change is demanded through the Entra check, carries the version it
/// was read at, and writes its audit entry in the same transaction; a command repeated with its key changes nothing again.
/// </summary>
public sealed class ProjectAdministration(
    IProjectRepository projects,
    IProjectEnvironmentRepository environments,
    IProjectMemberRepository members,
    IChangeRequestRepository changeRequests,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    InventoryGroups inventoried,
    IInventoryScanRepository scans,
    IAuthorizer authorizer,
    IActionGuard guard,
    ICurrentUser user,
    TimeProvider time)
{
    private static readonly JsonSerializerOptions ChangeJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<ProjectsOverviewDto> ListAsync(CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadProjects);
        var listedProjects = await projects.ListAsync(ProjectProjections.Project, cancellationToken).ConfigureAwait(false);
        var listedEnvironments = await environments.ListAsync(ProjectProjections.Environment, cancellationToken).ConfigureAwait(false);
        var listedMembers = await members.ListAsync(ProjectProjections.Member, cancellationToken).ConfigureAwait(false);

        var configured = inventoried.Configured.Select(g => new InventoryGroupKey(g.SubscriptionId, g.ResourceGroupName)).ToList();
        var (unmapped, moreUnmapped) = await UnmappedAsync(configured, cancellationToken).ConfigureAwait(false);
        var shownEnvironments = listedEnvironments.Take(ProjectEnvironment.ListMaxCount).ToList();
        var shownGroups = shownEnvironments.Select(e => new InventoryGroupKey(e.SubscriptionId, e.ResourceGroup)).Distinct(GroupKeyComparer.Instance).ToList();
        var shared = await SharedAsync(shownGroups, cancellationToken).ConfigureAwait(false);
        var scanned = await ScannedAsync(shownGroups, cancellationToken).ConfigureAwait(false);

        return new ProjectsOverviewDto(
            [.. listedProjects.Take(Project.ListMaxCount)],
            [.. shownEnvironments.Select(e => e with
            {
                Scanned = scanned.Contains(new InventoryGroupKey(e.SubscriptionId, e.ResourceGroup)),
                Sharing = shared.TryGetValue(new InventoryGroupKey(e.SubscriptionId, e.ResourceGroup), out var group) ? SharedGroupNames.OtherThan(e.ProjectId, group) : null,
            })],
            [.. listedMembers.Take(ProjectMember.ListMaxCount)],
            unmapped,
            MoreThanListed: listedProjects.Count > Project.ListMaxCount
                || listedEnvironments.Count > ProjectEnvironment.ListMaxCount
                || listedMembers.Count > ProjectMember.ListMaxCount,
            MoreUnmappedThanListed: moreUnmapped);
    }

    public async Task<int> CreateProjectAsync(CreateProjectCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        var projectId = 0;
        await WithNameRefusalAsync(command.Name, exceptProjectId: 0, () => unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                // A retry after a commit whose answer was lost finds the project the first attempt wrote.
                if (await projects.GetForUpdateByCreationKeyAsync(command.CommandKey, ct).ConfigureAwait(false) is { } existing)
                {
                    projectId = await CreatedBeforeAsync(
                        command.CommandKey, AuditEntry.ProjectCreated, AuditSubject.Project, existing.Id, string.Equals(existing.Key, command.Key, StringComparison.Ordinal), actor, ct).ConfigureAwait(false);
                    return;
                }

                await RequireUnusedKeyAsync(command.CommandKey, ct).ConfigureAwait(false);
                var project = Project.Create(command.CommandKey, command.Key, command.Name);
                await RequireUnusedNameAsync(project, ct).ConfigureAwait(false);
                projects.Add(project);
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                Audit(command.CommandKey, AuditEntry.ProjectCreated, actor, AuditSubject.Project, project.Id, before: null, after: Values(project));
                projectId = project.Id;
            },
            cancellationToken), cancellationToken).ConfigureAwait(false);
        return projectId;
    }

    public async Task RenameProjectAsync(RenameProjectCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        await WithNameRefusalAsync(command.Name, command.ProjectId, () => unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await RanBeforeAsync(command.CommandKey, AuditEntry.ProjectRenamed, AuditSubject.Project, command.ProjectId, actor, ct).ConfigureAwait(false))
                {
                    return;
                }

                var project = await projects.GetForUpdateAsync(command.ProjectId, ct).ConfigureAwait(false) ?? throw ProjectNotFound();
                var before = Values(project);
                project.Rename(command.ExpectedVersion, command.Name);
                await RequireUnusedNameAsync(project, ct).ConfigureAwait(false);
                Audit(command.CommandKey, AuditEntry.ProjectRenamed, actor, AuditSubject.Project, project.Id, before, Values(project));
            },
            cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteProjectAsync(DeleteProjectCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await RanBeforeAsync(command.CommandKey, AuditEntry.ProjectDeleted, AuditSubject.Project, command.ProjectId, actor, ct).ConfigureAwait(false))
                {
                    return;
                }

                var project = await projects.GetForUpdateAsync(command.ProjectId, ct).ConfigureAwait(false) ?? throw ProjectNotFound();
                var environmentCount = await environments.CountInProjectAsync(project.Id, ct).ConfigureAwait(false);
                var memberCount = await members.CountInProjectAsync(project.Id, ct).ConfigureAwait(false);
                project.ConfirmDelete(command.ExpectedVersion, environmentCount, memberCount);
                projects.Remove(project);
                Audit(command.CommandKey, AuditEntry.ProjectDeleted, actor, AuditSubject.Project, project.Id, Values(project), after: null);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> AddEnvironmentAsync(AddEnvironmentCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var group = ResourceGroupScope.Create(command.SubscriptionId, command.ResourceGroup?.Trim() ?? string.Empty);
        var actor = user.UserId;
        var environmentId = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await environments.GetForUpdateByCreationKeyAsync(command.CommandKey, ct).ConfigureAwait(false) is { } existing)
                {
                    environmentId = await CreatedBeforeAsync(
                        command.CommandKey, AuditEntry.EnvironmentAdded, AuditSubject.Environment, existing.Id, existing.ProjectId == command.ProjectId, actor, ct).ConfigureAwait(false);
                    return;
                }

                await RequireUnusedKeyAsync(command.CommandKey, ct).ConfigureAwait(false);
                var project = await projects.GetForUpdateAsync(command.ProjectId, ct).ConfigureAwait(false) ?? throw ProjectNotFound();
                var environment = project.AddEnvironment(command.ExpectedProjectVersion, command.CommandKey, command.Name, group.SubscriptionId, group.ResourceGroupName, command.Kind, command.IsProduction);
                environments.Add(environment);
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                Audit(command.CommandKey, AuditEntry.EnvironmentAdded, actor, AuditSubject.Environment, environment.Id, before: null, after: Values(environment));
                environmentId = environment.Id;
            },
            cancellationToken).ConfigureAwait(false);
        return environmentId;
    }

    public async Task ChangeEnvironmentAsync(ChangeEnvironmentCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var group = ResourceGroupScope.Create(command.SubscriptionId, command.ResourceGroup?.Trim() ?? string.Empty);
        var actor = user.UserId;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await RanBeforeAsync(command.CommandKey, AuditEntry.EnvironmentChanged, AuditSubject.Environment, command.EnvironmentId, actor, ct).ConfigureAwait(false))
                {
                    return;
                }

                var environment = await environments.GetForUpdateAsync(command.EnvironmentId, ct).ConfigureAwait(false) ?? throw EnvironmentNotFound();
                var before = Values(environment);
                var hasOpenChangeRequests = await changeRequests.AnyOpenInEnvironmentAsync(environment.Id, ct).ConfigureAwait(false);
                environment.Change(command.ExpectedVersion, command.Name, group.SubscriptionId, group.ResourceGroupName, command.Kind, command.IsProduction, hasOpenChangeRequests);
                Audit(command.CommandKey, AuditEntry.EnvironmentChanged, actor, AuditSubject.Environment, environment.Id, before, Values(environment));
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveEnvironmentAsync(RemoveEnvironmentCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await RanBeforeAsync(command.CommandKey, AuditEntry.EnvironmentRemoved, AuditSubject.Environment, command.EnvironmentId, actor, ct).ConfigureAwait(false))
                {
                    return;
                }

                var environment = await environments.GetForUpdateAsync(command.EnvironmentId, ct).ConfigureAwait(false) ?? throw EnvironmentNotFound();
                var hasChangeRequests = await changeRequests.AnyInEnvironmentAsync(environment.Id, ct).ConfigureAwait(false);
                environment.ConfirmRemove(command.ExpectedVersion, hasChangeRequests);
                environments.Remove(environment);
                Audit(command.CommandKey, AuditEntry.EnvironmentRemoved, actor, AuditSubject.Environment, environment.Id, Values(environment), after: null);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> AddMemberAsync(AddMemberCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        var memberId = 0;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await members.GetForUpdateByCreationKeyAsync(command.CommandKey, ct).ConfigureAwait(false) is { } existing)
                {
                    memberId = await CreatedBeforeAsync(
                        command.CommandKey, AuditEntry.MemberAdded, AuditSubject.Member, existing.Id,
                        existing.ProjectId == command.ProjectId && existing.MemberObjectId == command.MemberObjectId, actor, ct).ConfigureAwait(false);
                    return;
                }

                await RequireUnusedKeyAsync(command.CommandKey, ct).ConfigureAwait(false);
                var project = await projects.GetForUpdateAsync(command.ProjectId, ct).ConfigureAwait(false) ?? throw ProjectNotFound();
                var member = project.AddMember(command.ExpectedProjectVersion, command.CommandKey, command.MemberObjectId, command.DisplayName, command.Email);
                members.Add(member);
                await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                Audit(command.CommandKey, AuditEntry.MemberAdded, actor, AuditSubject.Member, member.Id, before: null, after: Values(member));
                memberId = member.Id;
            },
            cancellationToken).ConfigureAwait(false);
        return memberId;
    }

    public async Task RemoveMemberAsync(RemoveMemberCommand command, CancellationToken cancellationToken)
    {
        await guard.DemandAsync(AppAction.ManageProjects, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var actor = user.UserId;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                if (await RanBeforeAsync(command.CommandKey, AuditEntry.MemberRemoved, AuditSubject.Member, command.ProjectMemberId, actor, ct).ConfigureAwait(false))
                {
                    return;
                }

                var member = await members.GetForUpdateAsync(command.ProjectMemberId, ct).ConfigureAwait(false) ?? throw MemberNotFound();
                member.ConfirmVersion(command.ExpectedVersion);
                members.Remove(member);
                Audit(command.CommandKey, AuditEntry.MemberRemoved, actor, AuditSubject.Member, member.Id, Values(member), after: null);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task RequireUnusedNameAsync(Project project, CancellationToken cancellationToken)
    {
        if (await projects.AnyNamedAsync(project.Name, project.Id, cancellationToken).ConfigureAwait(false))
        {
            throw NameTaken();
        }
    }

    /// <returns>Whether this same command (action, subject and Admin) already ran with <paramref name="commandKey"/>.</returns>
    /// <exception cref="DomainException"><see cref="ProjectErrorCodes.CreationKeyInUse"/> when another command used the key.</exception>
    private async Task<bool> RanBeforeAsync(Guid commandKey, string action, AuditSubject subject, int subjectId, int actor, CancellationToken cancellationToken)
    {
        var used = await audit.GetByCreationKeyAsync(commandKey, ProjectProjections.KeyUse, cancellationToken).ConfigureAwait(false);
        if (used is null)
        {
            return false;
        }

        return string.Equals(used.Action, action, StringComparison.Ordinal) && used.Subject == subject && used.SubjectId == subjectId && used.ActorUserId == actor
            ? true
            : throw KeyInUse();
    }

    private async Task<int> CreatedBeforeAsync(Guid commandKey, string action, AuditSubject subject, int createdId, bool sameValues, int actor, CancellationToken cancellationToken) =>
        sameValues && await RanBeforeAsync(commandKey, action, subject, createdId, actor, cancellationToken).ConfigureAwait(false)
            ? createdId
            : throw KeyInUse();

    private async Task RequireUnusedKeyAsync(Guid commandKey, CancellationToken cancellationToken)
    {
        if (await audit.ExistsAsync(commandKey, cancellationToken).ConfigureAwait(false))
        {
            throw KeyInUse();
        }
    }

    private static DomainException KeyInUse() =>
        new(ProjectErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "That command key was used for another change.");

    // Two saves can both pass the name check; the unique index then refuses the second. Whether the name or another key
    // collided is asked again afterwards, so the refusal names what was taken.
    private async Task WithNameRefusalAsync(string name, int exceptProjectId, Func<Task> change, CancellationToken cancellationToken)
    {
        try
        {
            await change().ConfigureAwait(false);
        }
        catch (DomainException exception) when (exception.Code == PersistenceErrorCodes.DuplicateKey)
        {
            if (await projects.AnyNamedAsync(name, exceptProjectId, cancellationToken).ConfigureAwait(false))
            {
                throw NameTaken();
            }

            throw;
        }
    }

    private static DomainException NameTaken() =>
        new(ProjectErrorCodes.NameTaken, DomainErrorKind.Validation, "Another project has this name.");

    private void Audit(Guid commandKey, string action, int actor, AuditSubject subject, int subjectId, object? before, object? after) =>
        audit.Add(AuditEntry.ProjectChange(
            commandKey, action, actor, subject, subjectId, JsonSerializer.Serialize(new { before, after }, ChangeJsonOptions), time.GetUtcNow()));

    private async Task<(IReadOnlyList<UnmappedGroupDto> Groups, bool More)> UnmappedAsync(List<InventoryGroupKey> configured, CancellationToken cancellationToken)
    {
        var unmapped = new List<UnmappedGroupDto>();
        foreach (var chunk in configured.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            var mapped = (await environments.ListVisibleAmongAsync(InventoryScope.Mapped, chunk, cancellationToken).ConfigureAwait(false)).ToHashSet(GroupKeyComparer.Instance);
            unmapped.AddRange(chunk.Where(g => !mapped.Contains(g)).Select(g => new UnmappedGroupDto(g.SubscriptionId, g.ResourceGroup)));
            if (unmapped.Count > InventoryScan.LatestPerGroupMaxCount)
            {
                break;
            }
        }

        return (
            [.. unmapped.OrderBy(g => g.ResourceGroup, ResourceGroupNames.Comparer).ThenBy(g => g.SubscriptionId).Take(InventoryScan.LatestPerGroupMaxCount)],
            unmapped.Count > InventoryScan.LatestPerGroupMaxCount);
    }

    private async Task<Dictionary<InventoryGroupKey, SharedGroup>> SharedAsync(List<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        var shared = new Dictionary<InventoryGroupKey, SharedGroup>(GroupKeyComparer.Instance);
        foreach (var chunk in groups.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            foreach (var group in await environments.ListSharedAmongAsync(chunk, cancellationToken).ConfigureAwait(false))
            {
                shared[group.Group] = group;
            }
        }

        return shared;
    }

    private async Task<HashSet<InventoryGroupKey>> ScannedAsync(List<InventoryGroupKey> groups, CancellationToken cancellationToken)
    {
        var scanned = new HashSet<InventoryGroupKey>(GroupKeyComparer.Instance);
        foreach (var chunk in groups.Chunk(InventoryScan.LatestPerGroupMaxCount))
        {
            scanned.UnionWith(await scans.ListScannedAmongAsync(chunk, cancellationToken).ConfigureAwait(false));
        }

        return scanned;
    }

    private static object Values(Project project) => new { project.Key, project.Name };

    private static object Values(ProjectEnvironment environment) =>
        new { environment.ProjectId, environment.Name, environment.SubscriptionId, environment.ResourceGroup, Kind = environment.Kind.ToString(), environment.IsProduction };

    // The ledger is append-only and kept for good: the person's object ID, name and email stay in the purgeable temporal history only.
    private static object Values(ProjectMember member) => new { member.ProjectId };

    private static DomainException ProjectNotFound() =>
        new(ProjectErrorCodes.ProjectNotFound, DomainErrorKind.NotFound, "The project doesn't exist.");

    private static DomainException EnvironmentNotFound() =>
        new(ProjectErrorCodes.EnvironmentNotFound, DomainErrorKind.NotFound, "The environment doesn't exist.");

    private static DomainException MemberNotFound() =>
        new(ProjectErrorCodes.MemberNotFound, DomainErrorKind.NotFound, "The member doesn't exist.");
}

// Property access and constructors only: the repositories translate these to SQL.
internal static class ProjectProjections
{
    public static readonly Expression<Func<Project, ProjectDto>> Project = p => new ProjectDto(p.Id, p.Version, p.Key, p.Name);

    public static readonly Expression<Func<ProjectEnvironment, ProjectEnvironmentDto>> Environment = e =>
        new ProjectEnvironmentDto(e.Id, e.Version, e.ProjectId, e.Name, e.SubscriptionId, e.ResourceGroup, e.Kind, e.IsProduction, false, null);

    public static readonly Expression<Func<ProjectMember, ProjectMemberDto>> Member = m => new ProjectMemberDto(m.Id, m.Version, m.ProjectId, m.MemberObjectId, m.DisplayName, m.Email);

    public static readonly Expression<Func<AuditEntry, ProjectKeyUse>> KeyUse = a => new ProjectKeyUse(a.Action, a.Subject, a.SubjectId, a.ActorUserId);
}

internal sealed record ProjectKeyUse(string Action, AuditSubject? Subject, int? SubjectId, int? ActorUserId);
