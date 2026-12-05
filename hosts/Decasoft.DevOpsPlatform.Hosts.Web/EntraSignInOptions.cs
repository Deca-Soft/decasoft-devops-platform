using System.Net;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class EntraSignInOptions
{
    public const string SectionName = "AzureAd";

    public string? Instance { get; set; }

    public string? TenantId { get; set; }

    public string? Authority { get; set; }

    public string? ClientId { get; set; }

    public IList<EntraClientCredentialOptions> ClientCredentials { get; } = [];
}

internal sealed class EntraClientCredentialOptions
{
    public string? SourceType { get; set; }
}

internal sealed class EntraSignInOptionsValidator(IHostEnvironment environment) : IValidateOptions<EntraSignInOptions>
{
    private const string MicrosoftInstance = "https://login.microsoftonline.com/";

    public ValidateOptionsResult Validate(string? name, EntraSignInOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        // Empty counts as unset, as in Microsoft.Identity.Web.
        if (string.IsNullOrEmpty(options.Authority))
        {
            ValidateInstanceAndTenant(options, failures);
        }
        else if (!string.IsNullOrEmpty(options.Instance) || !string.IsNullOrEmpty(options.TenantId))
        {
            // Microsoft.Identity.Web would send the sign-in to Authority and redeem the code at Instance and TenantId.
            failures.Add("AzureAd:Authority replaces AzureAd:Instance and AzureAd:TenantId: set Authority alone, or Instance and TenantId.");
        }
        else
        {
            ValidateAuthority(options.Authority, failures);
        }

        if (!IsNonEmptyGuid(options.ClientId))
        {
            failures.Add("AzureAd:ClientId must be the app registration's GUID.");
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
        else if (!string.Equals(instance.AbsoluteUri, MicrosoftInstance, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"AzureAd:Instance must be {MicrosoftInstance}; a local development provider goes in AzureAd:Authority.");
        }

        if (!IsNonEmptyGuid(options.TenantId))
        {
            failures.Add("AzureAd:TenantId must be the tenant's GUID; 'common', 'organizations' and 'consumers' would admit other tenants.");
        }
    }

    private void ValidateAuthority(string authority, List<string> failures)
    {
        var segments = Uri.TryCreate(authority, UriKind.Absolute, out var uri) ? uri.AbsolutePath.Trim('/').Split('/') : [];
        if (uri is null || uri.Scheme != Uri.UriSchemeHttps || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || segments.Length != 2 || !IsNonEmptyGuid(segments[0]) || segments[1] != "v2.0")
        {
            failures.Add("AzureAd:Authority must be https://<host>/<tenant GUID>/v2.0; 'common', 'organizations' and 'consumers' would admit other tenants.");
        }
        else if (!IsMicrosoft(uri) && !(environment.IsDevelopment() && IsLoopback(uri)))
        {
            failures.Add(environment.IsDevelopment()
                ? $"AzureAd:Authority must be on {MicrosoftInstance}, or in Development on https://localhost or https://127.0.0.1."
                : $"AzureAd:Authority must be on {MicrosoftInstance} outside Development.");
        }
    }

    private static bool IsMicrosoft(Uri uri) =>
        string.Equals(uri.GetLeftPart(UriPartial.Authority) + "/", MicrosoftInstance, StringComparison.OrdinalIgnoreCase);

    private static bool IsLoopback(Uri uri) =>
        uri.Host == "localhost" || (IPAddress.TryParse(uri.Host, out var address) && address.Equals(IPAddress.Loopback));

    private static bool IsNonEmptyGuid(string? value) =>
        Guid.TryParse(value, out var guid) && guid != Guid.Empty;
}
