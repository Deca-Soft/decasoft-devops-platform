using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class EntraSignInOptions
{
    public const string SectionName = "AzureAd";

    public string? Instance { get; set; }

    public string? TenantId { get; set; }

    public string? ClientId { get; set; }

    public IList<EntraClientCredentialOptions> ClientCredentials { get; } = [];
}

internal sealed class EntraClientCredentialOptions
{
    public string? SourceType { get; set; }
}

internal sealed class EntraSignInOptionsValidator : IValidateOptions<EntraSignInOptions>
{
    public ValidateOptionsResult Validate(string? name, EntraSignInOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        if (!Uri.TryCreate(options.Instance, UriKind.Absolute, out var instance) || instance.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("AzureAd:Instance must be an absolute https URL.");
        }

        if (!IsNonEmptyGuid(options.TenantId))
        {
            failures.Add("AzureAd:TenantId must be the tenant's GUID; 'common', 'organizations' and 'consumers' would admit other tenants.");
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

    private static bool IsNonEmptyGuid(string? value) =>
        Guid.TryParse(value, out var guid) && guid != Guid.Empty;
}
