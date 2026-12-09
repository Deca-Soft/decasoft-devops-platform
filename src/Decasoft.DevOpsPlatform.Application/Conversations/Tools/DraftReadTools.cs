using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Tools;

/// <param name="Provenance">As the submit check computes it from the stored rows (docs/23 §4.4 "Provenance").</param>
/// <param name="MatchesAzureText">The value appears in Azure text a tool result held; where it matched is not said.</param>
public sealed record DraftParameterState(string Name, string Value, string Provenance, bool MatchesAzureText);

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
    DraftPreview Preview);

public sealed record RequestValue(string Name, string? Value);

/// <param name="CurrentValues">The request's newest version's values, from its newest preview; null when no preview holds them.</param>
/// <param name="SavedDraftVersion">The draft version the person last saved as a request version; null before the first save.</param>
public sealed record DraftRequestState(int ChangeRequestId, int CurrentRequestVersion, IReadOnlyList<RequestValue>? CurrentValues, int? SavedDraftVersion, int? SavedAsRequestVersion);

/// <param name="Draft">Null until the first proposal.</param>
/// <param name="Request">The request the draft is saved as, or proposes the next version of; null when it has none.</param>
public sealed record DraftGetResult(int DraftVersion, DraftState? Draft, DraftRequestState? Request);

internal sealed record OwnDraft(int DraftVersion, string? DraftJson, int? ChangeRequestId);

internal sealed record RequestVersions(int VersionCount, DateTimeOffset? SavedAtUtc);

/// <summary><c>drafts_get_v1</c>: the conversation's draft, its owner's only (docs/23 §4.2).</summary>
public sealed class DraftsGetTool(
    IConversationRepository conversations, IInventoryToolReads reads, IVisibleScopeResolver scopes, IChangeRequestRepository requests, IPreviewRunRepository previews, IProjectRepository projects, TimeProvider time)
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

    protected override async Task<object> RunAsync(NoInput input, ToolScope scope, CancellationToken cancellationToken) =>
        await GetAsync(scope.ConversationId, scope.UserId, cancellationToken).ConfigureAwait(false);

    /// <summary>The draft as its owner reads it, for the tool and for the proposal panel alike.</summary>
    public async Task<DraftGetResult> GetAsync(int conversationId, int userId, CancellationToken cancellationToken)
    {
        var own = await conversations.GetOwnedByIdAsync(conversationId, userId, c => new OwnDraft(c.DraftVersion, c.DraftJson, c.DraftChangeRequestId), cancellationToken)
            .ConfigureAwait(false) ?? throw Conversation.NotFoundError();
        var draft = ConversationDraft.Read(own.DraftJson);
        var (request, savedAtUtc) = own.ChangeRequestId is { } requestId ? await RequestAsync(requestId, draft?.Saved, cancellationToken).ConfigureAwait(false) : (null, null);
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

        var rows = await DraftProvenance.ReadRowsAsync(conversations, conversationId, userId, cancellationToken).ConfigureAwait(false);
        var projectName = await projects.GetAsync(draft.ProjectId, p => p.Name, cancellationToken).ConfigureAwait(false) ?? draft.ProjectKey;
        var saved = draft.Saved is { } s && s.DraftVersion == own.DraftVersion ? s : null;
        int? savedAfter = saved is not null && savedAtUtc is { } at ? DraftProvenance.SequenceAt(rows, at) : null;
        var fields = DraftProvenance.Check(draft, projectName, rows.ConvertAll(r => new TranscriptRow(r.Sequence, r.Origin, r.ContentJson)), savedAfter);
        var preview = saved is null
            ? DraftFindings.NotSaved
            : DraftFindings.Preview(await previews.GetLatestForVersionAsync(saved.ChangeRequestId, saved.RequestVersion, DraftFindings.Summary, cancellationToken).ConfigureAwait(false), time.GetUtcNow());
        return new DraftGetResult(
            own.DraftVersion,
            new DraftState(
                draft.BlueprintKey,
                draft.BlueprintVersion,
                draft.ProjectKey,
                draft.EnvironmentName,
                draft.IsProduction,
                [.. draft.Parameters.Select((p, i) => new DraftParameterState(p.Name, p.Value, fields[i].Provenance.WireName(), fields[i].MatchesAzureText))],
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

    private async Task<(DraftRequestState? State, DateTimeOffset? SavedAtUtc)> RequestAsync(int requestId, DraftSaved? saved, CancellationToken cancellationToken)
    {
        var savedNumber = saved?.ChangeRequestId == requestId ? saved.RequestVersion : 0;
        var versions = await requests.GetVisibleAsync(
            requestId,
            scopes.ResolveRequests(),
            r => new RequestVersions(r.VersionCount, r.Versions.Where(v => v.Number == savedNumber).Select(v => (DateTimeOffset?)v.CreatedAtUtc).FirstOrDefault()),
            cancellationToken).ConfigureAwait(false);
        if (versions is null)
        {
            return (null, null);
        }

        IReadOnlyList<RequestValue>? values = null;
        if (versions.VersionCount > 0
            && await previews.GetLatestForVersionAsync(requestId, versions.VersionCount, r => new StoredDeployment(r.Deployment), cancellationToken).ConfigureAwait(false) is { } stored)
        {
            values = [.. PreviewDeployment.Read(stored.Deployment).Inputs.Values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => new RequestValue(v.Key, v.Value))];
        }

        return (new DraftRequestState(requestId, versions.VersionCount, values, saved?.DraftVersion, saved?.RequestVersion), versions.SavedAtUtc);
    }

    private sealed record TargetName(string Name, string Type);

    private sealed record StoredDeployment(string Deployment);
}
