using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.Previews;

/// <summary>What only the host knows about the preview identity: its environment and the tenant people sign in to.</summary>
internal sealed class PreviewIdentityHostValidator(IHostEnvironment environment, IOptions<EntraSignInOptions> signIn) : IValidateOptions<PreviewIdentityOptions>
{
    public ValidateOptionsResult Validate(string? name, PreviewIdentityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Credential == PreviewCredentialKind.None)
        {
            // Unset, every preview fails; only a developer's machine may run that way, as with the Entra check.
            return environment.IsDevelopment()
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("Azure:Preview:Credential is required outside Development: previews run only under their own identity.");
        }

        // A managed identity takes no tenant; one given for it is still held to the sign-in tenant.
        if ((options.Credential == PreviewCredentialKind.CertificateFromUserStore || options.TenantId != Guid.Empty)
            && Guid.TryParse(signIn.Value.TenantId, out var signInTenant)
            && options.TenantId != signInTenant)
        {
            return ValidateOptionsResult.Fail("Azure:Preview:TenantId must be AzureAd:TenantId: previews read the groups of the tenant people sign in to.");
        }

        return ValidateOptionsResult.Success;
    }
}
