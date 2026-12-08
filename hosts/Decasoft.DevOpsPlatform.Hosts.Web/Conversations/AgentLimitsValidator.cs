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
        Duration(failures, nameof(AgentLimits.MessageDeadline), options.MessageDeadline, AgentLimits.MessageDeadlineCeiling);
        Duration(failures, nameof(AgentLimits.ToolTimeout), options.ToolTimeout, AgentLimits.ToolTimeoutCeiling);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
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
