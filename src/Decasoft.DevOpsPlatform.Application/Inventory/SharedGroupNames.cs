using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Inventory;

/// <summary>Names at most <see cref="SharedGroup.ProjectsMaxCount"/> projects, and says there are more only when some are left unnamed.</summary>
internal static class SharedGroupNames
{
    public static SharedGroupDto All(SharedGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return Named(group.Projects, group.MoreProjects);
    }

    public static SharedGroupDto OtherThan(int projectId, SharedGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return Named([.. group.Projects.Where(p => p.ProjectId != projectId)], group.MoreProjects);
    }

    private static SharedGroupDto Named(IReadOnlyList<SharingProject> projects, bool moreThanListed) =>
        new([.. projects.Take(SharedGroup.ProjectsMaxCount).Select(p => p.Name)], moreThanListed || projects.Count > SharedGroup.ProjectsMaxCount);
}
