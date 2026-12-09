using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

public sealed record ToolEnvironment(string Name, string Kind, bool IsProduction);

public sealed record ToolProject(string Key, string Name, IReadOnlyList<ToolEnvironment> Environments);

public sealed record ProjectsResult(IReadOnlyList<ToolProject> Projects, bool Truncated);

internal sealed record ProjectRow(int Id, string Key, string Name);

internal sealed record EnvironmentRow(int ProjectId, string Name, EnvironmentKind Kind, bool IsProduction);

/// <summary><c>projects_list_mine_v1</c>: the projects the person sees, with their environments (docs/23 §4.2, §5).</summary>
public sealed class ProjectsListMineTool(IProjectRepository projects, IProjectEnvironmentRepository environments, IVisibleScopeResolver scopes) : AgentTool<NoInput>, IAgentToolDescription
{
    public static string ToolName => "projects_list_mine_v1";

    public static AppAction ToolAction => AppAction.ListOwnProjects;

    public static string ToolDescription => "Lists the projects the person can see, with each project's environments: name, kind and production flag.";

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override async Task<object> RunAsync(NoInput input, CancellationToken cancellationToken)
    {
        var scope = scopes.Resolve();
        IReadOnlyList<ProjectRow> rows = scope.Kind switch
        {
            InventoryScopeKind.None => [],
            InventoryScopeKind.Member => await projects.ListForMemberAsync(scope.MemberObjectId!.Value, p => new ProjectRow(p.Id, p.Key, p.Name), cancellationToken).ConfigureAwait(false),
            _ => await projects.ListAsync(p => new ProjectRow(p.Id, p.Key, p.Name), cancellationToken).ConfigureAwait(false),
        };
        var truncated = rows.Count > Project.ListMaxCount;
        var kept = rows.Take(Project.ListMaxCount).ToList();
        var mapped = kept.Count == 0 ? [] : await environments.ListInProjectsAsync(
            [.. kept.Select(p => p.Id)], e => new EnvironmentRow(e.ProjectId, e.Name, e.Kind, e.IsProduction), cancellationToken).ConfigureAwait(false);
        truncated |= mapped.Count > ProjectEnvironment.ListMaxCount;
        var byProject = mapped.Take(ProjectEnvironment.ListMaxCount).ToLookup(e => e.ProjectId);
        return new ProjectsResult(
            [.. kept.Select(p => new ToolProject(p.Key, p.Name, [.. byProject[p.Id].Select(e => new ToolEnvironment(e.Name, e.Kind.ToString(), e.IsProduction))]))],
            truncated);
    }
}

public sealed record ToolBlueprintParameter(string Name, string Summary);

public sealed record ToolBlueprint(string Key, int Version, string Title, IReadOnlyList<string> AllowedEnvironmentKinds, IReadOnlyList<ToolBlueprintParameter> Parameters);

public sealed record BlueprintsResult(IReadOnlyList<ToolBlueprint> Blueprints);

/// <summary><c>blueprints_list_v1</c>: the golden paths the person may draft (docs/23 §4.2).</summary>
public sealed class BlueprintsListTool : AgentTool<NoInput>, IAgentToolDescription
{
    public static string ToolName => "blueprints_list_v1";

    public static AppAction ToolAction => AppAction.ListBlueprints;

    public static string ToolDescription => "Lists the golden-path blueprints the person may draft, with the environment kinds each allows and a summary of each parameter.";

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override Task<object> RunAsync(NoInput input, CancellationToken cancellationToken) =>
        Task.FromResult<object>(new BlueprintsResult(
        [
            .. BlueprintRegistry.All.Select(b => new ToolBlueprint(
                b.Key, b.Version, b.Title, [.. b.EnvironmentKinds.Select(k => k.ToString())], [.. b.Fields.Select(f => new ToolBlueprintParameter(f.Name, Summary(f)))])),
        ]));

    private static string Summary(BlueprintField field) => field switch
    {
        TextField text => text.PatternHint is null
            ? $"Text of {text.MinLength} to {text.MaxLength} characters from \"{text.AllowedCharacters}\"."
            : $"Text of {text.MinLength} to {text.MaxLength} characters from \"{text.AllowedCharacters}\". {text.PatternHint}",
        ChoiceField choice => $"One of: {string.Join(", ", choice.AllowedValues)}.",
        AddressListField addresses => $"Up to {addresses.MaxAddresses} public IPv4 addresses separated by commas, with no spaces. Empty allows none.",
        _ => "A value the blueprint validates.",
    };
}
