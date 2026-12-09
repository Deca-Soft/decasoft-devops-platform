using Decasoft.DevOpsPlatform.Application.Conversations;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Conversations;

/// <summary>No chat limit may pass its ceiling in code (docs/23 §10), whatever the configuration says.</summary>
internal sealed class AgentLimitsValidator : IValidateOptions<AgentLimits>
{
    public ValidateOptionsResult Validate(string? name, AgentLimits options)
    {
        ArgumentNullException.ThrowIfNull(options);

        List<string> failures = [];
        Count(failures, nameof(AgentLimits.MaxMessageCharacters), options.MaxMessageCharacters, AgentLimits.MessageCharactersCeiling);
        Count(failures, nameof(AgentLimits.MaxUserMessages), options.MaxUserMessages, AgentLimits.UserMessagesCeiling);
        Count(failures, nameof(AgentLimits.MaxModelCallsPerMessage), options.MaxModelCallsPerMessage, AgentLimits.ModelCallsCeiling);
        Count(failures, nameof(AgentLimits.MaxToolCallsPerMessage), options.MaxToolCallsPerMessage, AgentLimits.ToolCallsCeiling);
        Count(failures, nameof(AgentLimits.MaxToolResultBytes), options.MaxToolResultBytes, AgentLimits.ToolResultBytesCeiling);
        Count(failures, nameof(AgentLimits.MaxTokensPerCall), options.MaxTokensPerCall, AgentLimits.MaxTokensPerCallCeiling);
        Count(failures, nameof(AgentLimits.MaxAssistantMessageBytes), options.MaxAssistantMessageBytes, AgentLimits.AssistantMessageBytesCeiling);
        Duration(failures, nameof(AgentLimits.MessageDeadline), options.MessageDeadline, AgentLimits.MessageDeadlineCeiling);
        Duration(failures, nameof(AgentLimits.ToolTimeout), options.ToolTimeout, AgentLimits.ToolTimeoutCeiling);
        Duration(failures, nameof(AgentLimits.ClaimWait), options.ClaimWait, AgentLimits.ClaimWaitCeiling);
        Duration(failures, nameof(AgentLimits.ReviewStepDeadline), options.ReviewStepDeadline, AgentLimits.ReviewStepDeadlineCeiling);
        Count(failures, nameof(AgentLimits.ReviewMaxInputBytes), options.ReviewMaxInputBytes, AgentLimits.ReviewMaxInputBytesCeiling);
        Count(failures, nameof(AgentLimits.ReviewRecentMessages), options.ReviewRecentMessages, AgentLimits.ReviewRecentMessagesCeiling);
        Count(failures, nameof(AgentLimits.ReviewMaxTokens), options.ReviewMaxTokens, AgentLimits.ReviewMaxTokensCeiling);
        Count(failures, nameof(AgentLimits.MaxSubmitChecksPerConversation), options.MaxSubmitChecksPerConversation, AgentLimits.SubmitChecksPerConversationCeiling);
        Count(failures, nameof(AgentLimits.MaxReviewChainsPerUserPerDay), options.MaxReviewChainsPerUserPerDay, AgentLimits.ReviewChainsPerUserPerDayCeiling);
        Lease(failures, options);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // The start-up rules of docs/23 §6.2: a stale worker's last call ends before its turn can be claimed again.
    private static void Lease(List<string> failures, AgentLimits options)
    {
        if (options.ModelCallTimeout <= TimeSpan.Zero || options.LeaseRenewAfter <= TimeSpan.Zero)
        {
            failures.Add($"{AgentLimits.SectionName}:{nameof(AgentLimits.ModelCallTimeout)} and {AgentLimits.SectionName}:{nameof(AgentLimits.LeaseRenewAfter)} must be more than zero.");
        }

        if (options.LeaseDuration <= options.ModelCallTimeout + AgentLimits.LeaseMargin)
        {
            failures.Add($"{AgentLimits.SectionName}:{nameof(AgentLimits.LeaseDuration)} must be more than {AgentLimits.SectionName}:{nameof(AgentLimits.ModelCallTimeout)} plus {AgentLimits.LeaseMargin.TotalSeconds:0} seconds.");
        }

        if (options.LeaseDuration <= AgentLimits.ToolCallClientTimeout + AgentLimits.LeaseMargin)
        {
            failures.Add($"{AgentLimits.SectionName}:{nameof(AgentLimits.LeaseDuration)} must be more than the tool-call timeout ({AgentLimits.ToolCallClientTimeout.TotalSeconds:0} seconds) plus {AgentLimits.LeaseMargin.TotalSeconds:0} seconds.");
        }

        if (options.LeaseRenewAfter > options.LeaseDuration / 4)
        {
            failures.Add($"{AgentLimits.SectionName}:{nameof(AgentLimits.LeaseRenewAfter)} must be at most a quarter of {AgentLimits.SectionName}:{nameof(AgentLimits.LeaseDuration)}.");
        }
    }

    private static void Count(List<string> failures, string setting, int value, int ceiling)
    {
        if (value < 1 || value > ceiling)
        {
            failures.Add($"{AgentLimits.SectionName}:{setting} must be from 1 to {ceiling}.");
        }
    }

    private static void Duration(List<string> failures, string setting, TimeSpan value, TimeSpan ceiling)
    {
        if (value <= TimeSpan.Zero || value > ceiling)
        {
            failures.Add($"{AgentLimits.SectionName}:{setting} must be more than zero and at most {ceiling:c}.");
        }
    }
}
