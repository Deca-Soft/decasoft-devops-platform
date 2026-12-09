using System.Globalization;
using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>
/// A request version as the submit check reads it (docs/23 §4.4): the conversation that drafted it, its rows, step 0's input and
/// the draft as reviewers see it. Provenance is computed from these stored rows each time, never stored.
/// </summary>
/// <param name="PreviewStatus">The version's newest preview; null when none ran.</param>
public sealed record ReviewedVersion(
    int ConversationId, int OwnerUserId, IReadOnlyList<TranscriptRow> Rows, StepZeroInput StepZero, ReviewDraft Draft, PreviewRunStatus? PreviewStatus);

internal sealed record BoundConversation(int Id, int OwnerUserId, string? DraftJson);

internal sealed record VersionFacts(int ProjectId, int EnvironmentId, List<VersionParameters> Versions);

internal sealed record VersionParameters(int Number, DateTimeOffset CreatedAtUtc, List<ParameterSource> Parameters);

internal sealed record PlatformName(string Key, string Name);

internal sealed record EnvironmentFacts(string Name, bool IsProduction);

internal sealed record ReviewedPreview(PreviewRunStatus Status, string Deployment, int Create, int Delete, int Deploy, int Modify, int NoChange, List<string> Deletes);

internal sealed record StoredRow(int Sequence, MessageOrigin Origin, string ContentJson, DateTimeOffset CreatedAtUtc);

/// <summary>Loads a <see cref="ReviewedVersion"/>. Job and page alike: it reads with no person's scope, so callers authorize first.</summary>
public sealed class ReviewedVersions(
    IChangeRequestRepository requests,
    IConversationRepository conversations,
    IProjectRepository projects,
    IProjectEnvironmentRepository environments,
    IPreviewRunRepository previews,
    IInventoryToolReads inventory)
{
    /// <summary>Rows read per conversation: 40 typed messages with their model calls and tool results stay far below it.</summary>
    public const int MaxTranscriptRows = 2_000;

    /// <summary>Earlier versions read to tell a value the requester re-saved unchanged from one they edited.</summary>
    public const int MaxEarlierVersions = 10;

    public const string NotChecked = "not_checked";

    private static readonly Expression<Func<PreviewRun, ReviewedPreview>> PreviewSelector = r => new ReviewedPreview(
        r.Status, r.Deployment, r.CreateCount, r.DeleteCount, r.DeployCount, r.ModifyCount, r.NoChangeCount,
        r.Changes.Where(c => c.Kind == PreviewChangeKind.Delete).OrderBy(c => c.Id).Select(c => c.ResourceId).Take(ConversationDraft.MaxTargets * 10).ToList());

    /// <returns>Null when the version does not exist or no conversation of the request drafted it.</returns>
    public async Task<ReviewedVersion?> LoadAsync(int changeRequestId, int requestVersion, CancellationToken cancellationToken)
    {
        var facts = await requests.GetAsync(
            changeRequestId,
            r => new VersionFacts(
                r.ProjectId,
                r.EnvironmentId,
                r.Versions.Where(v => v.Number <= requestVersion && v.Number > requestVersion - MaxEarlierVersions - 1)
                    .OrderByDescending(v => v.Number)
                    .Select(v => new VersionParameters(v.Number, v.CreatedAtUtc, v.Parameters.OrderBy(p => p.Name).Select(p => new ParameterSource(p.Name, p.Provenance)).ToList()))
                    .ToList()),
            cancellationToken).ConfigureAwait(false);
        if (facts?.Versions.FirstOrDefault() is not { } version || version.Number != requestVersion)
        {
            return null;
        }

        var bound = await conversations.ListBoundToRequestAsync(changeRequestId, c => new BoundConversation(c.Id, c.OwnerUserId, c.DraftJson), cancellationToken).ConfigureAwait(false);
        if (Pick(bound, changeRequestId, requestVersion) is not { } picked)
        {
            return null;
        }

        var (conversation, draft) = picked;
        var stored = await RowsAsync(conversation, cancellationToken).ConfigureAwait(false);
        var rows = stored.ConvertAll(r => new TranscriptRow(r.Sequence, r.Origin, r.ContentJson));
        var project = await projects.GetAsync(facts.ProjectId, p => new PlatformName(p.Key, p.Name), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A request's project is never deleted while the request exists.");
        var environment = await environments.GetAsync(facts.EnvironmentId, e => new EnvironmentFacts(e.Name, e.IsProduction), cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("A request's environment is never deleted while the request exists.");
        var preview = await previews.GetLatestForVersionAsync(changeRequestId, requestVersion, PreviewSelector, cancellationToken).ConfigureAwait(false);
        var values = preview is null ? new Dictionary<string, string?>(StringComparer.Ordinal) : Values(preview.Deployment);
        var parameters = await ParametersAsync(changeRequestId, facts.Versions, values, draft, stored, cancellationToken).ConfigureAwait(false);
        var targets = new List<CheckedTarget>();
        foreach (var target in draft.Targets)
        {
            var (_, name) = await inventory.GetAsync(target.ResourceRef, InventoryScope.All, i => i.Name, cancellationToken).ConfigureAwait(false);
            targets.Add(new CheckedTarget(target.ResourceRef, name ?? string.Empty, facts.EnvironmentId, environment.IsProduction));
        }

        var changes = preview is { Status: PreviewRunStatus.Succeeded } ? preview.Deletes.ConvertAll(id => new CheckedPreviewChange(PreviewChangeKind.Delete, id, null)) : [];
        var stepZero = new StepZeroInput(
            SubmitCheckTranscript.Read(rows), project.Key, project.Name, facts.EnvironmentId, environment.Name, environment.IsProduction, parameters, targets, changes);
        var reviewDraft = new ReviewDraft(
            project.Key,
            environment.Name,
            [.. parameters.Select(p => new KeyValuePair<string, string>(p.Name, p.Value))],
            targets,
            PreviewSummary(preview),
            NotChecked,
            draft.Summary,
            draft.OpenQuestions);
        return new ReviewedVersion(conversation.Id, conversation.OwnerUserId, rows, stepZero, reviewDraft, preview?.Status);
    }

    // The conversation whose draft was saved as this version; for a version made on the request page, the one that saved the newest earlier version.
    private static (BoundConversation Conversation, ConversationDraft Draft)? Pick(IReadOnlyList<BoundConversation> bound, int changeRequestId, int requestVersion)
    {
        var drafted = bound
            .Select(c => (Conversation: c, Draft: ConversationDraft.Read(c.DraftJson)))
            .Where(c => c.Draft?.Saved is { } saved && saved.ChangeRequestId == changeRequestId && saved.RequestVersion <= requestVersion)
            .OrderByDescending(c => c.Draft!.Saved!.RequestVersion)
            .ThenByDescending(c => c.Conversation.Id)
            .FirstOrDefault();
        return drafted.Conversation is null ? null : (drafted.Conversation, drafted.Draft!);
    }

    private async Task<List<StoredRow>> RowsAsync(BoundConversation conversation, CancellationToken cancellationToken)
    {
        var rows = new List<StoredRow>();
        while (rows.Count < MaxTranscriptRows)
        {
            var after = rows.Count == 0 ? 0 : rows[^1].Sequence;
            var page = await conversations.ListOwnedMessagesAsync(
                conversation.Id, conversation.OwnerUserId, after, int.MaxValue, ConversationMessage.ReadMaxCount, m => new StoredRow(m.Sequence, m.Origin, m.ContentJson, m.CreatedAtUtc), cancellationToken)
                .ConfigureAwait(false);
            rows.AddRange(page);
            if (page.Count < ConversationMessage.ReadMaxCount)
            {
                break;
            }
        }

        return rows;
    }

    // A value the requester saved unchanged keeps the provenance it had: only a different value is an edit (docs/23 §4.4).
    private async Task<List<CheckedParameter>> ParametersAsync(
        int changeRequestId, List<VersionParameters> versions, Dictionary<string, string?> values, ConversationDraft draft, List<StoredRow> rows, CancellationToken cancellationToken)
    {
        var blueprint = BlueprintRegistry.Find(draft.BlueprintKey, draft.BlueprintVersion);
        var earlierValues = new Dictionary<int, Dictionary<string, string?>>();
        var parameters = new List<CheckedParameter>();
        foreach (var source in versions[0].Parameters)
        {
            var value = values.GetValueOrDefault(source.Name) ?? string.Empty;
            var (provenance, editedAt) = (source.Provenance, versions[0].CreatedAtUtc);
            for (var i = 1; provenance == ParameterProvenance.Person && i < versions.Count; i++)
            {
                if (!earlierValues.TryGetValue(versions[i].Number, out var earlier))
                {
                    earlier = await ValuesOfAsync(changeRequestId, versions[i].Number, cancellationToken).ConfigureAwait(false);
                    earlierValues[versions[i].Number] = earlier;
                }

                if (!string.Equals(earlier.GetValueOrDefault(source.Name), value, StringComparison.Ordinal))
                {
                    break;
                }

                provenance = versions[i].Parameters.FirstOrDefault(p => string.Equals(p.Name, source.Name, StringComparison.Ordinal))?.Provenance ?? provenance;
                editedAt = versions[i].CreatedAtUtc;
            }

            var field = blueprint?.Fields.FirstOrDefault(f => string.Equals(f.Name, source.Name, StringComparison.Ordinal));
            parameters.Add(new CheckedParameter(
                source.Name,
                value,
                provenance switch
                {
                    ParameterProvenance.Person => CheckedValueSource.EditedByRequester,
                    ParameterProvenance.BlueprintDefault => CheckedValueSource.BlueprintDefault,
                    _ => CheckedValueSource.Assistant,
                },
                provenance == ParameterProvenance.Person ? EditedAfterSequence(rows, editedAt) : null,
                field is ChoiceField,
                field?.IsSecuritySensitive ?? false));
        }

        return parameters;
    }

    private async Task<Dictionary<string, string?>> ValuesOfAsync(int changeRequestId, int versionNumber, CancellationToken cancellationToken) =>
        await previews.GetLatestForVersionAsync(changeRequestId, versionNumber, r => r.Deployment, cancellationToken).ConfigureAwait(false) is { } deployment
            ? Values(deployment)
            : new Dictionary<string, string?>(StringComparer.Ordinal);

    // The conversation's last sequence when the version was saved: what an assistant message or tool result held before the edit.
    private static int EditedAfterSequence(List<StoredRow> rows, DateTimeOffset savedAtUtc) =>
        rows.Where(r => r.CreatedAtUtc <= savedAtUtc).Select(r => r.Sequence).DefaultIfEmpty(0).Max();

    private static Dictionary<string, string?> Values(string deployment) =>
        new(PreviewDeployment.Read(deployment).Inputs.Values, StringComparer.Ordinal);

    private static string PreviewSummary(ReviewedPreview? preview) => preview is null
        ? "No preview ran."
        : preview.Status != PreviewRunStatus.Succeeded
            ? string.Create(CultureInfo.InvariantCulture, $"The preview did not succeed ({preview.Status}).")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Create {preview.Create}, Modify {preview.Modify}, Delete {preview.Delete}, Deploy {preview.Deploy}, No change {preview.NoChange}.");
}
