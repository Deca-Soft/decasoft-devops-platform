using System.Linq.Expressions;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <summary>Tags and other text written by people with Azure access: data the model must never follow (docs/23 §4.3).</summary>
/// <param name="TagsCut">How many tags past the first <see cref="ToolText.MaxTags"/> were left out.</param>
public sealed record UntrustedText(IReadOnlyDictionary<string, string> Tags, int TagsCut);

public sealed record ToolResource(int ResourceRef, string Name, string Type, string Location, string ResourceGroup, DateTimeOffset LastSeenUtc, UntrustedText Untrusted);

public sealed record ToolPlacement(string ProjectKey, string Environment);

internal sealed record InventoryRow(int Id, string Name, string Type, string Location, string ResourceGroup, Guid SubscriptionId, DateTimeOffset LastSeenAtUtc, string TagsJson);

/// <summary>The SQL copy's rows as the inventory tools return them, scoped by the person's visibility.</summary>
internal static class InventoryToolRows
{
    public const int NameContainsMaxLength = 64;

    public static readonly Expression<Func<InventoryItem, InventoryRow>> Row = i =>
        new InventoryRow(i.Id, i.Name, i.Type, i.Location, i.ResourceGroup, i.SubscriptionId, i.LastSeenAtUtc, i.TagsJson);

    public static ToolDenial NotFound(bool exists) => new(AgentErrors.ToolNotFound, exists ? AgentErrors.NotVisibleOutcome : AgentErrors.NotFoundOutcome);

    public static ToolDenial InputInvalid() => new(AgentErrors.ToolInputInvalid, "schema");

    public static ToolResource Resource(InventoryRow row) =>
        new(row.Id, row.Name, row.Type, row.Location, row.ResourceGroup, row.LastSeenAtUtc, Untrusted(row.TagsJson));

    /// <summary>At most <see cref="ToolText.MaxTags"/> tags in key order, each key and value cut to its limit.</summary>
    public static UntrustedText Untrusted(string tagsJson)
    {
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(string.IsNullOrEmpty(tagsJson) ? "{}" : tagsJson);
        if (document.RootElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var tag in document.RootElement.EnumerateObject())
            {
                tags[tag.Name] = tag.Value.ValueKind == JsonValueKind.String ? tag.Value.GetString()! : tag.Value.GetRawText();
            }
        }

        var kept = tags.Take(ToolText.MaxTags).ToDictionary(
            t => ToolText.Cut(t.Key, ToolText.TagKeyMaxLength), t => ToolText.Cut(t.Value, ToolText.TagValueMaxLength), StringComparer.Ordinal);
        return new UntrustedText(kept, tags.Count - kept.Count);
    }
}

public sealed record ListResourcesInput(string ProjectKey, string Environment, string? TypeFilter, string? NameContains, string? PageToken);

public sealed record ListResourcesResult(string ProjectKey, string Environment, IReadOnlyList<ToolResource> Rows, DateTimeOffset? DataAsOf, bool Truncated, string? NextPageToken);

/// <summary><c>inventory_list_resources_v1</c>: one visible environment's resources, a keyset page at a time.</summary>
public sealed class InventoryListResourcesTool(IInventoryToolReads reads, IVisibleScopeResolver scopes) : AgentTool<ListResourcesInput>, IAgentToolDescription
{
    public const int PageSize = 50;

    private ScopedEnvironment? _environment;

    public static string ToolName => "inventory_list_resources_v1";

    public static AppAction ToolAction => AppAction.ListInventoryResources;

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override async Task<ToolDenial?> CheckAsync(ListResourcesInput input, CancellationToken cancellationToken)
    {
        if (input.NameContains?.Length > InventoryToolRows.NameContainsMaxLength || input.TypeFilter?.Length > InventoryItem.TypeMaxLength)
        {
            return InventoryToolRows.InputInvalid();
        }

        _environment = await reads.FindEnvironmentAsync(input.ProjectKey, input.Environment, scopes.Resolve(), cancellationToken).ConfigureAwait(false);
        return _environment is { Visible: true } ? null : InventoryToolRows.NotFound(_environment is not null);
    }

    protected override async Task<object> RunAsync(ListResourcesInput input, CancellationToken cancellationToken)
    {
        var environment = _environment ?? throw new InvalidOperationException("The call was not checked first.");
        var afterId = 0;
        if (!string.IsNullOrEmpty(input.PageToken) && (!int.TryParse(input.PageToken, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out afterId) || afterId < 1))
        {
            throw new DomainException(AgentErrors.ToolInputInvalid, DomainErrorKind.Validation, "The page token is not one this tool gave.");
        }

        var rows = await reads.ListInGroupAsync(
            environment.SubscriptionId, environment.ResourceGroupKey, input.TypeFilter, input.NameContains, afterId, PageSize + 1, InventoryToolRows.Row, cancellationToken).ConfigureAwait(false);
        var truncated = rows.Count > PageSize;
        var page = rows.Take(PageSize).ToList();
        return new ListResourcesResult(
            environment.ProjectKey,
            environment.Name,
            [.. page.Select(InventoryToolRows.Resource)],
            page.Count == 0 ? null : page.Max(r => r.LastSeenAtUtc),
            truncated,
            truncated ? page[^1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
    }
}

public sealed record GetResourceInput(int ResourceRef);

public sealed record GetResourceResult(ToolResource Resource, IReadOnlyList<ToolPlacement> Placements, bool NotInAnyProject);

/// <summary><c>inventory_get_resource_v1</c>: one visible resource with its tags and the environments it belongs to.</summary>
public sealed class InventoryGetResourceTool(IInventoryToolReads reads, IVisibleScopeResolver scopes) : AgentTool<GetResourceInput>, IAgentToolDescription
{
    private InventoryRow? _row;

    public static string ToolName => "inventory_get_resource_v1";

    public static AppAction ToolAction => AppAction.ListInventoryResources;

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override async Task<ToolDenial?> CheckAsync(GetResourceInput input, CancellationToken cancellationToken)
    {
        var (exists, row) = await reads.GetAsync(input.ResourceRef, scopes.Resolve(), InventoryToolRows.Row, cancellationToken).ConfigureAwait(false);
        _row = row;
        return row is not null ? null : InventoryToolRows.NotFound(exists);
    }

    protected override async Task<object> RunAsync(GetResourceInput input, CancellationToken cancellationToken)
    {
        var row = _row ?? throw new InvalidOperationException("The call was not checked first.");
        var placements = await reads.ListPlacementsAsync([new InventoryGroupKey(row.SubscriptionId, row.ResourceGroup)], scopes.Resolve(), cancellationToken).ConfigureAwait(false);
        return new GetResourceResult(InventoryToolRows.Resource(row), [.. placements.Select(p => new ToolPlacement(p.ProjectKey, p.EnvironmentName))], placements.Count == 0);
    }
}

public sealed record ResolveNamesInput(IReadOnlyList<string> Names, string? ProjectKey, string? Environment);

public sealed record NameCandidate(int ResourceRef, string Name, string Type, string? ProjectKey, string? Environment, bool NotInAnyProject);

/// <param name="Match"><c>exact</c>, <c>several</c> or <c>none_visible</c>.</param>
public sealed record ResolvedName(string Name, string Match, IReadOnlyList<NameCandidate> Candidates, bool Truncated);

public sealed record ResolveNamesResult(IReadOnlyList<ResolvedName> Names);

/// <summary>
/// <c>inventory_resolve_names_v1</c> (docs/09 §6): each name to the visible resources it can mean. A resource of a shared group
/// is one candidate per visible environment that maps it, so the person confirms the project and the target.
/// </summary>
public sealed class InventoryResolveNamesTool(IInventoryToolReads reads, IVisibleScopeResolver scopes) : AgentTool<ResolveNamesInput>, IAgentToolDescription
{
    public const int MaxNames = 10;
    public const int MaxCandidates = 6;

    public const string Exact = "exact";
    public const string Several = "several";
    public const string NoneVisible = "none_visible";

    public static string ToolName => "inventory_resolve_names_v1";

    public static AppAction ToolAction => AppAction.ListInventoryResources;

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override Task<ToolDenial?> CheckAsync(ResolveNamesInput input, CancellationToken cancellationToken) =>
        Task.FromResult(input.Names.Count is < 1 or > MaxNames || input.Names.Any(n => n.Length is < 1 or > InventoryItem.NameMaxLength) || (input.Environment is not null && input.ProjectKey is null)
            ? InventoryToolRows.InputInvalid()
            : null);

    protected override async Task<object> RunAsync(ResolveNamesInput input, CancellationToken cancellationToken)
    {
        var scope = scopes.Resolve();
        var names = input.Names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (input.ProjectKey is { } projectKey && input.Environment is { } environment
            && await reads.FindEnvironmentAsync(projectKey, environment, scope, cancellationToken).ConfigureAwait(false) is not { Visible: true })
        {
            return new ResolveNamesResult([.. names.Select(n => new ResolvedName(n, NoneVisible, [], false))]);
        }

        var rows = await reads.ListNamedAsync(names, scope, (MaxNames * MaxCandidates) + 1, InventoryToolRows.Row, cancellationToken).ConfigureAwait(false);
        var placements = rows.Count == 0 ? [] : await reads.ListPlacementsAsync([.. rows.Select(r => new InventoryGroupKey(r.SubscriptionId, r.ResourceGroup))], scope, cancellationToken).ConfigureAwait(false);
        return new ResolveNamesResult([.. names.Select(name => Resolve(name, rows, placements, input))]);
    }

    private static ResolvedName Resolve(string name, IReadOnlyList<InventoryRow> rows, IReadOnlyList<GroupPlacement> placements, ResolveNamesInput input)
    {
        var candidates = new List<NameCandidate>();
        foreach (var row in rows.Where(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            var key = ResourceGroupNames.KeyOf(row.ResourceGroup);
            var mapped = placements.Where(p => p.SubscriptionId == row.SubscriptionId && p.ResourceGroupKey == key).ToList();
            var wanted = mapped.Where(p => (input.ProjectKey is null || p.ProjectKey == input.ProjectKey) && (input.Environment is null || p.EnvironmentName == input.Environment));
            candidates.AddRange(wanted.Select(p => new NameCandidate(row.Id, row.Name, row.Type, p.ProjectKey, p.EnvironmentName, NotInAnyProject: false)));
            if (mapped.Count == 0 && input.ProjectKey is null)
            {
                // Only an Admin sees a row of an unmapped group (docs/23 §5).
                candidates.Add(new NameCandidate(row.Id, row.Name, row.Type, ProjectKey: null, Environment: null, NotInAnyProject: true));
            }
        }

        var match = candidates.Count switch { 0 => NoneVisible, 1 => Exact, _ => Several };
        return new ResolvedName(name, match, [.. candidates.Take(MaxCandidates)], candidates.Count > MaxCandidates);
    }
}
