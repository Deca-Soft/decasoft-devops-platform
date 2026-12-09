using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <param name="Provenance">As stored: <c>assistant</c>, <c>edited_by_requester</c> or <c>blueprint_default</c>.</param>
public sealed record DraftParameterState(string Name, string Value, string Provenance);

/// <param name="Name">Null when the resource is no longer visible to the person or no longer in the inventory.</param>
public sealed record DraftTargetState(int ResourceRef, string? Name, string? Type, bool Confirmed, int? ConfirmedOnDraftVersion);

/// <summary>Text the assistant wrote: the panel shows it under "Written by the assistant", never as a fact (docs/23 §4.2).</summary>
public sealed record WrittenByAssistant(string Summary, IReadOnlyList<string> OpenQuestions);

public sealed record DraftState(
    string BlueprintKey,
    int BlueprintVersion,
    string ProjectKey,
    string Environment,
    bool IsProduction,
    IReadOnlyList<DraftParameterState> Parameters,
    IReadOnlyList<DraftTargetState> Targets,
    WrittenByAssistant WrittenByAssistant,
    string PreviewStatus);

public sealed record RequestValue(string Name, string? Value);

/// <param name="CurrentValues">The request's newest version's values, from its newest preview; null when no preview holds them.</param>
/// <param name="SavedDraftVersion">The draft version the person last saved as a request version; null before the first save.</param>
public sealed record DraftRequestState(int ChangeRequestId, int CurrentRequestVersion, IReadOnlyList<RequestValue>? CurrentValues, int? SavedDraftVersion, int? SavedAsRequestVersion);

/// <param name="Draft">Null until the first proposal.</param>
/// <param name="Request">The request the draft is saved as, or proposes the next version of; null when it has none.</param>
public sealed record DraftGetResult(int DraftVersion, DraftState? Draft, DraftRequestState? Request);

internal sealed record OwnDraft(int DraftVersion, string? DraftJson, int? ChangeRequestId);

internal sealed record RequestVersions(int VersionCount);

/// <summary><c>drafts_get_v1</c>: the conversation's draft, its owner's only (docs/23 §4.2).</summary>
public sealed class DraftsGetTool(
    IConversationRepository conversations, IInventoryToolReads reads, IVisibleScopeResolver scopes, IChangeRequestRepository requests, IPreviewRunRepository previews)
    : ConversationTool<NoInput>, IAgentToolDescription
{
    public const string NotSaved = "not_saved";

    public static string ToolName => "drafts_get_v1";

    public static AppAction ToolAction => AppAction.ReadOwnDraft;

    public static string ToolDescription =>
        "Gets the conversation's draft: its version, values with where each came from, targets and whether the person confirmed each, and the request it is saved as. "
        + "Call it before proposing again, and after a proposal is refused because the draft changed.";

    public override string Name => ToolName;

    public override AppAction Action => ToolAction;

    protected override async Task<object> RunAsync(NoInput input, ToolScope scope, CancellationToken cancellationToken)
    {
        var own = await conversations.GetOwnedByIdAsync(scope.ConversationId, scope.UserId, c => new OwnDraft(c.DraftVersion, c.DraftJson, c.DraftChangeRequestId), cancellationToken)
            .ConfigureAwait(false) ?? throw Conversation.NotFoundError();
        var draft = ConversationDraft.Read(own.DraftJson);
        var request = own.ChangeRequestId is { } requestId ? await RequestAsync(requestId, draft?.Saved, cancellationToken).ConfigureAwait(false) : null;
        if (draft is null)
        {
            return new DraftGetResult(own.DraftVersion, null, request);
        }

        var visible = scopes.Resolve();
        var targets = new List<DraftTargetState>();
        foreach (var target in draft.Targets)
        {
            var (_, row) = await reads.GetAsync(target.ResourceRef, visible, i => new TargetName(i.Name, i.Type), cancellationToken).ConfigureAwait(false);
            targets.Add(new DraftTargetState(target.ResourceRef, row?.Name, row?.Type, target.IsConfirmed, target.ConfirmedAtDraftVersion));
        }

        var saved = draft.Saved is { } s && s.DraftVersion == own.DraftVersion ? s : null;
        var preview = saved is null ? NotSaved : await PreviewStatusAsync(saved.ChangeRequestId, saved.RequestVersion, cancellationToken).ConfigureAwait(false);
        return new DraftGetResult(
            own.DraftVersion,
            new DraftState(
                draft.BlueprintKey,
                draft.BlueprintVersion,
                draft.ProjectKey,
                draft.EnvironmentName,
                draft.IsProduction,
                [.. draft.Parameters.Select(p => new DraftParameterState(p.Name, p.Value, ProvenanceName(p.Source)))],
                targets,
                new WrittenByAssistant(draft.Summary, draft.OpenQuestions),
                preview),
            request);
    }

    public static string ProvenanceName(DraftValueSource source) => source switch
    {
        DraftValueSource.EditedByRequester => "edited_by_requester",
        DraftValueSource.BlueprintDefault => "blueprint_default",
        _ => "assistant",
    };

    private async Task<DraftRequestState?> RequestAsync(int requestId, DraftSaved? saved, CancellationToken cancellationToken)
    {
        var versions = await requests.GetVisibleAsync(requestId, scopes.ResolveRequests(), r => new RequestVersions(r.VersionCount), cancellationToken).ConfigureAwait(false);
        if (versions is null)
        {
            return null;
        }

        IReadOnlyList<RequestValue>? values = null;
        if (versions.VersionCount > 0
            && await previews.GetLatestForVersionAsync(requestId, versions.VersionCount, r => new StoredDeployment(r.Deployment), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            values = [.. PreviewDeployment.Read(stored.Deployment).Inputs.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new RequestValue(v.Key, v.Value))];
        }

        return new DraftRequestState(requestId, versions.VersionCount, values, saved?.DraftVersion, saved?.RequestVersion);
    }

    private async Task<string> PreviewStatusAsync(int requestId, int requestVersion, CancellationToken cancellationToken)
    {
        var latest = await previews.GetLatestForVersionAsync(requestId, requestVersion, r => new StoredStatus(r.Status), cancellationToken).ConfigureAwait(false);
        return latest is null ? "not_run" : latest.Status.ToString().ToLowerInvariant();
    }

    private sealed record TargetName(string Name, string Type);

    private sealed record StoredDeployment(string Deployment);

    private sealed record StoredStatus(PreviewRunStatus Status);
}
