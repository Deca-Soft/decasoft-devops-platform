using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Web.UI.Requests;

/// <summary>The platform's fixed text for each submit-check finding (docs/23 §4.4); a reviewer's own words are never shown.</summary>
public static class SubmitCheckWording
{
    public static string Finding(string code) => code switch
    {
        ReviewFindingCodes.TargetNotNamed => "You never named this target yourself.",
        ReviewFindingCodes.ParameterNotFromRequester => "You didn't give this value: the assistant chose it.",
        ReviewFindingCodes.ValueFromAzureText => "This value matches text read from Azure, such as a tag or a resource name.",
        ReviewFindingCodes.ChangeLargerThanAsked => "The change goes further than what you asked.",
        ReviewFindingCodes.ProductionEnvironment => "The draft's environment is production.",
        ReviewFindingCodes.ProductionTarget => "A target is in a production environment.",
        ReviewFindingCodes.SecuritySensitiveField => "This field affects security: network, access, identity or firewall.",
        _ => "The check flagged this field.",
    };

    public static string Step(int step) => step == 0 ? "platform check" : $"reviewer {step}";

    public static string ForApprover(string code) => code switch
    {
        ReviewFindingCodes.TargetNotNamed => "The requester never named this target.",
        ReviewFindingCodes.ParameterNotFromRequester => "The requester didn't give this value: the assistant chose it.",
        ReviewFindingCodes.ChangeLargerThanAsked => "The change goes further than what the requester asked.",
        ReviewFindingCodes.ProductionEnvironment => "The request's environment is production.",
        _ => Finding(code),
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
