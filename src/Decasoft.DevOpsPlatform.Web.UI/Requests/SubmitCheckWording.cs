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
}
