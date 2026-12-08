using Decasoft.DevOpsPlatform.Application.Conversations;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Conversations;

/// <summary>The Web host never holds the Claude credential (docs/23 §2, §8.1): one found in its configuration stops it.</summary>
internal sealed class NoClaudeCredentialValidator(IConfiguration configuration) : IValidateOptions<AgentLimits>
{
    public const string SecretKey = "Claude:Credential:Secret";

    public ValidateOptionsResult Validate(string? name, AgentLimits options) =>
        string.IsNullOrEmpty(configuration[SecretKey])
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"{SecretKey} is set in the Web host's configuration; only the Agents host holds the Claude credential.");
}
