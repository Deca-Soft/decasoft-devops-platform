using Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

/// <summary>What only the host knows about the execution identity: its environment, App Service, and the tenant people sign in to.</summary>
internal sealed class ExecutionIdentityHostValidator(IHostEnvironment environment, IConfiguration configuration, IOptions<EntraSignInOptions> signIn)
    : IValidateOptions<ExecutionIdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, ExecutionIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Credential != PreviewCredentialKind.AzureCli)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (!environment.IsDevelopment())
        {
            failures.Add(
                "Azure:Execution:Credential AzureCli is only for Development: runs would deploy as the person signed in to az on this machine. In Azure the execution identity is set up as a managed identity.");
        }

        if (!string.IsNullOrEmpty(configuration["WEBSITE_SITE_NAME"]))
        {
            failures.Add("Azure:Execution:Credential AzureCli is refused on App Service (WEBSITE_SITE_NAME is set).");
        }

        // An empty tenant is already refused by the identity rules.
        if (options.TenantId != Guid.Empty
            && Guid.TryParse(signIn.Value.TenantId, out var signInTenant)
            && options.TenantId != signInTenant)
        {
            failures.Add("Azure:Execution:TenantId must be AzureAd:TenantId: runs deploy as a person of the tenant people sign in to.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
