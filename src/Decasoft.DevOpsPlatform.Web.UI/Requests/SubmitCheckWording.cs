using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>The platform's fixed text for each submit-check finding (docs/23 §4.4); a reviewer's own words are never shown.</summary>
public static class SubmitCheckWording
{
    public static string Finding(string code, string? value = null) => code switch
    {
        ReviewFindingCodes.TargetNotNamed => "You never named this target yourself.",
        ReviewFindingCodes.ParameterNotFromRequester => "You didn't give this value: the assistant chose it.",
        ReviewFindingCodes.ValueFromAzureText => "This value matches text read from Azure, such as a tag or a resource name.",
        ReviewFindingCodes.ChangeLargerThanAsked => "The change goes further than what you asked.",
        ReviewFindingCodes.ProductionEnvironment => "The draft's environment is production.",
        ReviewFindingCodes.ProductionTarget => "A target is in a production environment.",
        ReviewFindingCodes.SecuritySensitiveField => "This field affects security: network, access, identity or firewall.",
        ReviewFindingCodes.LaterMessageDiffers => $"Your {LaterMessage(value)}",
        _ => "The check flagged this field.",
    };

    private static string LaterMessage(string? value) =>
        value is null ? "later message asks for a different value than this version holds." : $"later message asks for a different value; this version has {value}.";

    public static string Step(int step) => step == 0 ? "platform check" : $"reviewer {step}";

    public const string Running = "Checking the draft against what you asked…";

    public const string Anchor = "request-ai-check";

    public static bool NeedsAnswer(SubmitCheckFindingDto finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        return finding.Tier == ReviewFindingTier.MustAnswer && finding.AnswerKind is null;
    }

    public static int Unanswered(SubmitCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.Findings.Count(NeedsAnswer);
    }

    public static int ToAcknowledge(SubmitCheckDto check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.NeedsAcknowledgement ? check.Findings.Count(f => f.Tier != ReviewFindingTier.MustAnswer) : 0;
    }

    /// <summary>What a finished check that keeps Submit closed still needs, read from the same findings and acknowledgement that close it.</summary>
    public static string WhatSubmitWaitsFor(SubmitCheckDto check) => (Unanswered(check), ToAcknowledge(check)) switch
    {
        ( > 0 and var answer, > 0 and var acknowledge) => $"Answer {Findings(answer)} and acknowledge {acknowledge} to submit.",
        ( > 0 and var answer, _) => $"Answer {Findings(answer)} to submit.",
        (_, > 0 and var acknowledge) => $"Acknowledge {Findings(acknowledge)} to submit.",
        _ => "Review the AI check to submit.",
    };

    private static string Findings(int count) => count == 1 ? "1 finding" : $"{count} findings";

    public static string ForApprover(string code, string? value = null) => code switch
    {
        ReviewFindingCodes.TargetNotNamed => "The requester never named this target.",
        ReviewFindingCodes.ParameterNotFromRequester => "The requester didn't give this value: the assistant chose it.",
        ReviewFindingCodes.ChangeLargerThanAsked => "The change goes further than what the requester asked.",
        ReviewFindingCodes.ProductionEnvironment => "The request's environment is production.",
        ReviewFindingCodes.LaterMessageDiffers => $"The requester's {LaterMessage(value)}",
        _ => Finding(code, value),
    };

    public static string Side(ReviewSide side) => side == ReviewSide.Approver ? "Approver side" : "Requester side";

    public static string Chain(ApproverChainDto chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var label = chain.AfterSubmission ? "Found after submission" : Side(chain.Side);
        var steps = chain.Outcomes.Where(o => o.Step >= 1).Select(o => $"{Step(o.Step)} {Outcome(o.Outcome)}").ToList();
        return steps.Count == 0 ? $"{label}: no reviewer has finished yet" : $"{label}: {string.Join(", ", steps)}";
    }

    private static string Outcome(ReviewStepOutcome outcome) => outcome switch
    {
        ReviewStepOutcome.Ran => "ran",
        ReviewStepOutcome.NotNeeded => "not needed",
        ReviewStepOutcome.NotFinished => "did not finish",
        ReviewStepOutcome.Failed => "failed",
        ReviewStepOutcome.LimitReached => "daily limit reached",
        ReviewStepOutcome.CapReached => "limit for this conversation reached",
        _ => "unknown",
    };
}
