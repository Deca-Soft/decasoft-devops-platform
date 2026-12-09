using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>What only the host knows about the execution identity: whether this is a developer's machine.</summary>
internal sealed class ExecutionIdentityHostValidator(IHostEnvironment environment) : IValidateOptions<ExecutionIdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, ExecutionIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return options.Credential == PreviewCredentialKind.AzureCli && !environment.IsDevelopment()
            ? ValidateOptionsResult.Fail(
                "Azure:Execution:Credential AzureCli is only for Development: runs would deploy as the person signed in to az on this machine. In Azure the execution identity is a managed identity.")
            : ValidateOptionsResult.Success;
    }
}
