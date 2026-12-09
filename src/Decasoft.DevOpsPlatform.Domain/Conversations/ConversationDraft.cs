using System.Text.Json;
using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

public static class DraftErrorCodes
{
    public const string VersionConflict = "drafts.version_conflict";
    public const string Invalid = "drafts.invalid";
    public const string NoDraft = "drafts.no_draft";
    public const string TargetNotFound = "drafts.target_not_found";
    public const string TargetsUnconfirmed = "drafts.targets_unconfirmed";
    public const string RequestMismatch = "drafts.request_mismatch";
    public const string EnvironmentNotAllowed = "drafts.environment_not_allowed";
    public const string TargetOutsideEnvironment = "drafts.target_outside_environment";
    public const string TurnActive = "drafts.turn_active";
    public const string RequestEditedElsewhere = "drafts.request_edited_elsewhere";
}

/// <summary>
/// Where a draft value came from, as stored. The submit check derives the rest (<c>named_by_requester</c>, <c>echoed</c>,
/// <c>matches_azure_text</c>) from the transcript when it runs (docs/23 §4.4).
/// </summary>
public enum DraftValueSource
{
    Assistant = 1,
    EditedByRequester = 2,
    BlueprintDefault = 3,
}

public sealed record DraftParameter(string Name, string Value, DraftValueSource Source);

/// <param name="ConfirmedAtDraftVersion">The draft version the person confirmed the resource on; carried while only text changes.</param>
public sealed record DraftTarget(int ResourceRef, int? ConfirmedAtDraftVersion, int? ConfirmedByUserId)
{
    public bool IsConfirmed => ConfirmedAtDraftVersion is not null;
}

/// <summary>The draft version the person saved as a request version.</summary>
public sealed record DraftSaved(int DraftVersion, int ChangeRequestId, int RequestVersion);

/// <summary>What the person saved, as the submit check reads it: a later proposal does not change it (docs/23 §4.4).</summary>
public sealed record DraftSnapshot(string BlueprintKey, int BlueprintVersion, IReadOnlyList<DraftTarget> Targets, string Summary, IReadOnlyList<string> OpenQuestions);

/// <summary>What one <c>drafts_propose_*</c> call asks for, checked by the platform before it is stored (docs/23 §4.2).</summary>
public sealed record DraftProposal(
    string BlueprintKey,
    int BlueprintVersion,
    int ProjectId,
    int EnvironmentId,
    string ProjectKey,
    string EnvironmentName,
    bool IsProduction,
    IReadOnlyList<DraftParameter> Parameters,
    IReadOnlyList<int> TargetResourceRefs,
    string Summary,
    IReadOnlyList<string> OpenQuestions);

/// <summary>
/// A conversation's proposal as the platform stores it (docs/23 §4.2 "Drafts"): the person's request is made from it by the
/// person, never by the agent. <see cref="Summary"/> and <see cref="OpenQuestions"/> are model-authored text.
/// </summary>
public sealed partial class ConversationDraft
{
    public const int SummaryMaxLength = 500;
    public const int MaxOpenQuestions = 5;
    public const int OpenQuestionMaxLength = 300;
    public const int MaxTargets = 10;
    public const int MaxParameters = 64;
    public const int ValueMaxLength = 2048;
    public const int BlueprintKeyMaxLength = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private ConversationDraft(DraftProposal proposal, IReadOnlyList<DraftTarget> targets, DraftSaved? saved, DraftSnapshot? savedSnapshot)
    {
        BlueprintKey = proposal.BlueprintKey;
        BlueprintVersion = proposal.BlueprintVersion;
        ProjectId = proposal.ProjectId;
        EnvironmentId = proposal.EnvironmentId;
        ProjectKey = proposal.ProjectKey;
        EnvironmentName = proposal.EnvironmentName;
        IsProduction = proposal.IsProduction;
        Parameters = [.. proposal.Parameters];
        Targets = targets;
        Summary = proposal.Summary;
        OpenQuestions = [.. proposal.OpenQuestions];
        Saved = saved;
        SavedSnapshot = savedSnapshot;
    }

    public string BlueprintKey { get; }

    public int BlueprintVersion { get; }

    public int ProjectId { get; }

    public int EnvironmentId { get; }

    /// <summary>As they were when proposed; the ids are what the request is made from.</summary>
    public string ProjectKey { get; }

    public string EnvironmentName { get; }

    public bool IsProduction { get; }

    public IReadOnlyList<DraftParameter> Parameters { get; }

    public IReadOnlyList<DraftTarget> Targets { get; }

    public string Summary { get; }

    public IReadOnlyList<string> OpenQuestions { get; }

    public DraftSaved? Saved { get; }

    /// <summary>The draft as <see cref="Saved"/> saved it; null on a draft never saved.</summary>
    public DraftSnapshot? SavedSnapshot { get; }

    public bool AllTargetsConfirmed => Targets.All(t => t.IsConfirmed);

    public static ConversationDraft? Read(string? json)
    {
        if (json is null)
        {
            return null;
        }

        var stored = JsonSerializer.Deserialize<Stored>(json, Json) ?? throw new InvalidOperationException("A stored draft is empty.");
        return new ConversationDraft(
            new DraftProposal(stored.BlueprintKey, stored.BlueprintVersion, stored.ProjectId, stored.EnvironmentId, stored.ProjectKey, stored.EnvironmentName, stored.IsProduction, stored.Parameters, [], stored.Summary, stored.OpenQuestions),
            stored.Targets,
            stored.Saved,
            stored.SavedSnapshot);
    }

    public string Write() =>
        JsonSerializer.Serialize(new Stored(BlueprintKey, BlueprintVersion, ProjectId, EnvironmentId, ProjectKey, EnvironmentName, IsProduction, Parameters, Targets, Summary, OpenQuestions, Saved, SavedSnapshot), Json);

    /// <summary>
    /// The draft after a proposal: a change of blueprint, project, environment, any parameter or the target set clears every
    /// confirmation; a proposal that changes only <see cref="Summary"/> or <see cref="OpenQuestions"/> carries them (docs/23 §4.2).
    /// </summary>
    internal static ConversationDraft Next(ConversationDraft? current, DraftProposal proposal)
    {
        Demand(proposal);
        var refs = proposal.TargetResourceRefs.Distinct().ToList();
        var carry = current is not null && current.SameChangeAs(proposal);
        IReadOnlyList<DraftTarget> targets = carry ? current!.Targets : [.. refs.Select(r => new DraftTarget(r, null, null))];
        return new ConversationDraft(proposal, targets, current?.Saved, current?.SavedSnapshot);
    }

    internal ConversationDraft Confirm(int resourceRef, int draftVersion, int userId)
    {
        if (!Targets.Any(t => t.ResourceRef == resourceRef))
        {
            throw new DomainException(DraftErrorCodes.TargetNotFound, DomainErrorKind.NotFound, "The draft has no such target.");
        }

        return With(
            [.. Targets.Select(t => t.ResourceRef == resourceRef && !t.IsConfirmed ? t with { ConfirmedAtDraftVersion = draftVersion, ConfirmedByUserId = userId } : t)],
            Saved,
            SavedSnapshot);
    }

    internal ConversationDraft WithSaved(DraftSaved saved) => With(Targets, saved, new DraftSnapshot(BlueprintKey, BlueprintVersion, Targets, Summary, OpenQuestions));

    private ConversationDraft With(IReadOnlyList<DraftTarget> targets, DraftSaved? saved, DraftSnapshot? savedSnapshot) =>
        new(new DraftProposal(BlueprintKey, BlueprintVersion, ProjectId, EnvironmentId, ProjectKey, EnvironmentName, IsProduction, Parameters, [], Summary, OpenQuestions), targets, saved, savedSnapshot);

    private bool SameChangeAs(DraftProposal proposal) =>
        string.Equals(BlueprintKey, proposal.BlueprintKey, StringComparison.Ordinal)
        && BlueprintVersion == proposal.BlueprintVersion
        && ProjectId == proposal.ProjectId
        && EnvironmentId == proposal.EnvironmentId
        && Parameters.Count == proposal.Parameters.Count
        && Parameters.All(p => proposal.Parameters.Any(q => string.Equals(p.Name, q.Name, StringComparison.Ordinal) && string.Equals(p.Value, q.Value, StringComparison.Ordinal)))
        && Targets.Select(t => t.ResourceRef).ToHashSet().SetEquals(proposal.TargetResourceRefs);

    private static void Demand(DraftProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var valid = proposal.BlueprintKey is { Length: > 0 and <= BlueprintKeyMaxLength }
            && proposal.BlueprintVersion > 0
            && proposal.ProjectId > 0
            && proposal.EnvironmentId > 0
            && proposal.ProjectKey is { Length: > 0 and <= 64 }
            && proposal.EnvironmentName is { Length: > 0 and <= 128 }
            && proposal.Parameters is { Count: <= MaxParameters }
            && proposal.Parameters.All(p => p is not null && ParameterName().IsMatch(p.Name ?? string.Empty) && p.Value is { Length: <= ValueMaxLength } && Enum.IsDefined(p.Source))
            && proposal.Parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == proposal.Parameters.Count
            && proposal.TargetResourceRefs is { Count: <= MaxTargets }
            && proposal.TargetResourceRefs.All(r => r > 0)
            && proposal.Summary is { Length: <= SummaryMaxLength }
            && proposal.OpenQuestions is { Count: <= MaxOpenQuestions }
            && proposal.OpenQuestions.All(q => q is { Length: > 0 and <= OpenQuestionMaxLength });
        if (!valid)
        {
            throw new DomainException(DraftErrorCodes.Invalid, DomainErrorKind.Validation, "A draft holds a known blueprint, project and environment, at most 64 named values, 10 targets, a 500-character summary and 5 questions.");
        }
    }

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterName();

    private sealed record Stored(
        string BlueprintKey,
        int BlueprintVersion,
        int ProjectId,
        int EnvironmentId,
        string ProjectKey,
        string EnvironmentName,
        bool IsProduction,
        IReadOnlyList<DraftParameter> Parameters,
        IReadOnlyList<DraftTarget> Targets,
        string Summary,
        IReadOnlyList<string> OpenQuestions,
        DraftSaved? Saved,
        DraftSnapshot? SavedSnapshot = null);
}
