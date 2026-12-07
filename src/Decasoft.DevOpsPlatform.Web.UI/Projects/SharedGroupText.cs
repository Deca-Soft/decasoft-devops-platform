using Decasoft.DevOpsPlatform.Application.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Web.UI.Projects;

/// <summary>The tooltips of the shared-group badges (DOP-85).</summary>
public static class SharedGroupText
{
    public const string Unnamed = "Also used by other projects";

    /// <summary>An inventory row names every project that maps its group, or none for a member.</summary>
    public static string ForInventory(SharedGroupDto sharing)
    {
        ArgumentNullException.ThrowIfNull(sharing);
        return sharing.ProjectNames.Count == 0 ? Unnamed : $"Used by {Names(sharing.ProjectNames, sharing.MoreProjects)}";
    }

    /// <summary>An environment names the projects other than its own.</summary>
    public static string ForEnvironment(SharedGroupDto sharing)
    {
        ArgumentNullException.ThrowIfNull(sharing);
        return sharing.ProjectNames.Count == 0 ? Unnamed : $"Also used by {Names(sharing.ProjectNames, sharing.MoreProjects)}";
    }

    public static string ForProject(IReadOnlyCollection<SharedGroupDto> sharings)
    {
        ArgumentNullException.ThrowIfNull(sharings);
        var names = sharings.SelectMany(s => s.ProjectNames).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var more = names.Count > SharedGroup.ProjectsMaxCount || sharings.Any(s => s.MoreProjects);
        return names.Count == 0
            ? "Shares resource groups with other projects"
            : $"Shares resource groups with {Names([.. names.Take(SharedGroup.ProjectsMaxCount)], more)}";
    }

    private static string Names(IReadOnlyList<string> names, bool more) =>
        more ? $"{string.Join(", ", names)} and others"
        : names.Count == 1 ? names[0]
        : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}";
}
