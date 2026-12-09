using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>One stored row of a conversation as the submit check reads it.</summary>
public sealed record TranscriptRow(int Sequence, MessageOrigin Origin, string ContentJson);

public enum CheckedValueSource
{
    Assistant = 1,
    EditedByRequester = 2,
    BlueprintDefault = 3,
    EditedByApprover = 4,
}

/// <param name="SavedAfterSequence">For a value the requester edited, or a closed value: the conversation's last sequence when the version was saved.</param>
/// <param name="AllowedValues">
/// A blueprint closed-enum value's choices. The value is the requester's only when a typed message of theirs, by the save, holds it and no other
/// choice before any tool input holds it; informational when not from the requester.
/// </param>
public sealed record CheckedParameter(
    string Name,
    string Value,
    CheckedValueSource Source,
    int? SavedAfterSequence = null,
    IReadOnlyList<string>? AllowedValues = null,
    bool IsSecuritySensitive = false)
{
    public bool IsClosedValue => AllowedValues is not null;
}

public sealed record CheckedTarget(int ResourceRef, string Name, int EnvironmentId, bool IsProduction);

public sealed record CheckedPreviewChange(PreviewChangeKind Kind, string ResourceId, int? EnvironmentId);

public sealed record StepZeroInput(
    SubmitCheckTranscript Transcript,
    string ProjectKey,
    string ProjectName,
    int EnvironmentId,
    string EnvironmentName,
    bool IsProduction,
    IReadOnlyList<CheckedParameter> Parameters,
    IReadOnlyList<CheckedTarget> Targets,
    IReadOnlyList<CheckedPreviewChange> PreviewChanges);

/// <summary>A draft field as the check sees it; <c>drafts_get_v1</c> and the panel show the same values (docs/23 §4.4).</summary>
public sealed record CheckedField(string Field, string Value, ValueProvenance Provenance, bool MatchesAzureText);

public sealed record StepZeroFinding(string Code, ReviewFindingTier Tier, string Field, string Value)
{
    public byte[] SubjectSha256 => ReviewSubject.Hash(Code, Field, Value);
}

public sealed record StepZeroResult(IReadOnlyList<CheckedField> Fields, IReadOnlyList<StepZeroFinding> Findings);

public static class ReviewFields
{
    public const string ProjectKey = "projectKey";
    public const string Environment = "environment";
    public const string Preview = "preview";
    public const string TargetPrefix = "target:";

    public static string Target(int resourceRef) => TargetPrefix + resourceRef.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
