namespace Decasoft.DevOpsPlatform.Domain.Reviews;

/// <summary>The closed list of submit-check finding codes (docs/23 §4.4); reviewers may report no other.</summary>
public static class ReviewFindingCodes
{
    public const string TargetNotNamed = "target_not_named";
    public const string ParameterNotFromRequester = "parameter_not_from_requester";
    public const string ValueFromAzureText = "value_from_azure_text";
    public const string ChangeLargerThanAsked = "change_larger_than_asked";
    public const string ProductionEnvironment = "production_environment";
    public const string ProductionTarget = "production_target";
    public const string SecuritySensitiveField = "security_sensitive_field";
    public const string LaterMessageDiffers = "later_message_differs";

    public static IReadOnlyList<string> All { get; } =
        [TargetNotNamed, ParameterNotFromRequester, ValueFromAzureText, ChangeLargerThanAsked, ProductionEnvironment, ProductionTarget, SecuritySensitiveField, LaterMessageDiffers];

    /// <summary>The codes a reviewer may report; production and security-sensitive findings come only from step 0.</summary>
    public static IReadOnlyList<string> ReviewerCodes { get; } = [TargetNotNamed, ParameterNotFromRequester, ValueFromAzureText, ChangeLargerThanAsked, LaterMessageDiffers];

    /// <summary>Codes whose evidence is that the requester's words do not hold the value, so they may cite none.</summary>
    public static bool IsAbsence(string code) => code is TargetNotNamed or ParameterNotFromRequester;

    /// <summary>Codes whose evidence is the requester's own later message, so they must cite one; the approver side never has those words.</summary>
    public static bool NeedsRequesterMessage(string code) => code is LaterMessageDiffers;

    /// <summary>Answered only with the platform's <b>Yes, production</b>; no typed reason satisfies them.</summary>
    public static bool IsProduction(string code) => code is ProductionEnvironment or ProductionTarget;

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);
}

public enum ReviewFindingTier
{
    MustAnswer = 1,
    Informational = 2,
}

public enum ReviewSide
{
    Requester = 1,
    Approver = 2,
}

/// <summary>One reviewer's role: its side and its step. Each has its own prompt and prompt version.</summary>
public enum ReviewerRole
{
    Requester1 = 1,
    Requester2 = 2,
    Requester3 = 3,
    Approver1 = 4,
    Approver2 = 5,
    Approver3 = 6,
}

public static class ReviewerRoles
{
    public static IReadOnlyList<ReviewerRole> All { get; } = Enum.GetValues<ReviewerRole>();

    public static ReviewSide Side(this ReviewerRole role) => role <= ReviewerRole.Requester3 ? ReviewSide.Requester : ReviewSide.Approver;

    /// <returns>1, 2 or 3.</returns>
    public static int Step(this ReviewerRole role) => (((int)role - 1) % 3) + 1;

    public static ReviewerRole For(ReviewSide side, int step) =>
        step is >= 1 and <= 3 && Enum.IsDefined(side)
            ? (ReviewerRole)(((side == ReviewSide.Requester ? 0 : 3) + step))
            : throw new ArgumentOutOfRangeException(nameof(step), step, "A reviewer is step 1, 2 or 3 of a side.");
}

/// <summary>How a step of a chain ended (docs/23 §4.4); every step gets exactly one.</summary>
public enum ReviewStepOutcome
{
    Ran = 1,
    NotNeeded = 2,
    NotFinished = 3,
    Failed = 4,
    LimitReached = 5,
    CapReached = 6,
}

/// <summary>Where a draft field's value was first found in the conversation (docs/23 §4.4 "Provenance").</summary>
public enum ValueProvenance
{
    EditedByRequester = 1,
    NamedByRequester = 2,
    Echoed = 3,
    BlueprintDefault = 4,
    EditedByApprover = 5,
    Assistant = 6,
}

public static class ValueProvenances
{
    public static string WireName(this ValueProvenance provenance) => provenance switch
    {
        ValueProvenance.EditedByRequester => "edited_by_requester",
        ValueProvenance.NamedByRequester => "named_by_requester",
        ValueProvenance.Echoed => "echoed",
        ValueProvenance.BlueprintDefault => "blueprint_default",
        ValueProvenance.EditedByApprover => "edited_by_approver",
        ValueProvenance.Assistant => "assistant",
        _ => throw new ArgumentOutOfRangeException(nameof(provenance), provenance, null),
    };

    /// <summary>The provenances step 0 reports as <see cref="ReviewFindingCodes.ParameterNotFromRequester"/>.</summary>
    public static bool IsNotFromRequester(this ValueProvenance provenance) =>
        provenance is ValueProvenance.Assistant or ValueProvenance.Echoed or ValueProvenance.EditedByApprover;
}
