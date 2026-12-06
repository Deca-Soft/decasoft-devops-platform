using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class EntraSignInOptions
{
    public const string SectionName = "AzureAd";

    public string? Instance { get; set; }

    public string? TenantId { get; set; }

    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    public string? SignUpSignInPolicyId { get; set; }

    public string? ResetPasswordPolicyId { get; set; }

    public string? EditProfilePolicyId { get; set; }

    public IList<EntraClientCredentialOptions> ClientCredentials { get; } = [];
}

internal sealed class EntraClientCredentialOptions
{
    public string? SourceType { get; set; }
}

internal sealed class EntraSignInOptionsValidator(IHostEnvironment environment) : IValidateOptions<EntraSignInOptions>
{
    public ValidateOptionsResult Validate(string? name, EntraSignInOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        // Empty counts as unset, as in Microsoft.Identity.Web.
        if (string.IsNullOrEmpty(options.Authority))
        {
            ValidateInstanceAndTenant(options, failures);
        }
        else if (!environment.IsDevelopment())
        {
            // Only Instance and TenantId have been proven against Entra ID; Authority exists for tools/LocalOidc.
            failures.Add("AzureAd:Authority is only for a local development provider; outside Development set AzureAd:Instance and AzureAd:TenantId.");
        }
        else if (!string.IsNullOrEmpty(options.Instance) || !string.IsNullOrEmpty(options.TenantId))
        {
            // Microsoft.Identity.Web would send the sign-in to Authority and redeem the code at Instance and TenantId.
            failures.Add("AzureAd:Authority replaces AzureAd:Instance and AzureAd:TenantId: set Authority alone, or Instance and TenantId.");
        }
        else if (!TryReadAuthority(options.Authority, out var authority))
        {
            failures.Add("AzureAd:Authority must be exactly https://<host>/<tenant GUID>/v2.0; 'common', 'organizations' and 'consumers' would admit other tenants.");
        }
        else if (!SignInHosts.IsAllowed(authority, environment))
        {
            failures.Add($"AzureAd:Authority must be on {SignInHosts.MicrosoftInstance}, https://localhost or https://127.0.0.1.");
        }

        if (!IsNonEmptyGuid(options.ClientId))
        {
            failures.Add("AzureAd:ClientId must be the app registration's GUID.");
        }

        // A sign-up policy turns Microsoft.Identity.Web into B2C mode, which builds the authority from Domain instead of TenantId.
        foreach (var (key, value) in (ReadOnlySpan<(string, string?)>)[
            ("SignUpSignInPolicyId", options.SignUpSignInPolicyId),
            ("ResetPasswordPolicyId", options.ResetPasswordPolicyId),
            ("EditProfilePolicyId", options.EditProfilePolicyId)])
        {
            if (!string.IsNullOrEmpty(value))
            {
                failures.Add($"AzureAd:{key} is for Azure AD B2C and must stay empty.");
            }
        }

        if (options.ClientCredentials.Count == 0 || options.ClientCredentials.Any(credential => string.IsNullOrWhiteSpace(credential.SourceType)))
        {
            failures.Add("AzureAd:ClientCredentials must list at least one credential, each with a SourceType.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateInstanceAndTenant(EntraSignInOptions options, List<string> failures)
    {
        if (!Uri.TryCreate(options.Instance, UriKind.Absolute, out var instance) || instance.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("AzureAd:Instance must be an absolute https URL.");
        }
        else if (!string.Equals(options.Instance.TrimEnd('/') + "/", SignInHosts.MicrosoftInstance, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"AzureAd:Instance must be {SignInHosts.MicrosoftInstance}; a local development provider goes in AzureAd:Authority.");
        }

        if (!IsNonEmptyGuid(options.TenantId))
        {
            failures.Add("AzureAd:TenantId must be the tenant's GUID; 'common', 'organizations' and 'consumers' would admit other tenants.");
        }
    }

    // The raw text must already be the canonical form: Microsoft.Identity.Web uses the string, not the parsed URI.
    private static bool TryReadAuthority(string text, [NotNullWhen(true)] out Uri? authority)
    {
        authority = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/');
        if (segments.Length < 3 || !Guid.TryParseExact(segments[1], "D", out var tenant) || tenant == Guid.Empty)
        {
            return false;
        }

        var canonical = $"{uri.GetLeftPart(UriPartial.Authority)}/{segments[1]}/v2.0";
        if (!string.Equals(text, canonical, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(text, canonical + "/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        authority = uri;
        return true;
    }

    private static bool IsNonEmptyGuid(string? value) =>
        Guid.TryParse(value, out var guid) && guid != Guid.Empty;
}
