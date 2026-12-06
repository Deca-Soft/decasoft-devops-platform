using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web.Resource;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// Microsoft.Identity.Web copies most of the AzureAd section into the handler (MetadataAddress, Configuration,
// TokenValidationParameters, ...), so the options the handler will use are checked, not only the keys we read.
internal sealed class OpenIdConnectOptionsValidator(
    IHostEnvironment environment,
    IOptions<EntraSignInOptions> entra,
    MicrosoftIdentityIssuerValidatorFactory issuerValidators) : IValidateOptions<OpenIdConnectOptions>
{
    private static readonly TimeSpan MaxClockSkew = TokenValidationParameters.DefaultClockSkew;

    public ValidateOptionsResult Validate(string? name, OpenIdConnectOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (name != OpenIdConnectDefaults.AuthenticationScheme)
        {
            return ValidateOptionsResult.Skip;
        }

        var failures = new List<string>();
        string? authority = null;
        if (!SignInHosts.IsAllowed(options.Authority, environment))
        {
            failures.Add($"OpenIdConnect Authority '{options.Authority}' is not an allowed sign-in host.");
        }
        else if (!string.Equals(options.Authority.TrimEnd('/'), ConfiguredAuthority(entra.Value), StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("OpenIdConnect Authority must be the configured tenant's v2.0 endpoint.");
        }
        else
        {
            authority = options.Authority.TrimEnd('/');
            ValidateMetadataSource(failures, options, authority + "/.well-known/openid-configuration");
        }

        var parameters = options.TokenValidationParameters;
        AddIfOff(failures, parameters.RequireSignedTokens, "TokenValidationParameters.RequireSignedTokens");
        AddIfOff(failures, parameters.ValidateIssuer, "TokenValidationParameters.ValidateIssuer");
        AddIfOff(failures, parameters.ValidateAudience, "TokenValidationParameters.ValidateAudience");
        AddIfOff(failures, parameters.ValidateLifetime, "TokenValidationParameters.ValidateLifetime");
        AddIfOff(failures, parameters.RequireExpirationTime, "TokenValidationParameters.RequireExpirationTime");
        AddIfOff(failures, parameters.RequireAudience, "TokenValidationParameters.RequireAudience");
        ValidateTokenChecksAreNotWidened(failures, options, parameters, authority);
        AddIfOff(failures, options.ProtocolValidator.RequireNonce, "ProtocolValidator.RequireNonce");
        AddIfOff(failures, options.ProtocolValidator.RequireState, "ProtocolValidator.RequireState");
        AddIfOff(failures, options.RequireHttpsMetadata, "RequireHttpsMetadata");

        if (!(options.ResponseType ?? string.Empty).Split(' ').Contains("code", StringComparer.Ordinal))
        {
            failures.Add("OpenIdConnect ResponseType must include 'code'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // Microsoft.Identity.Web builds the authority from Instance and TenantId, or takes Authority as given (Development only).
    private static string ConfiguredAuthority(EntraSignInOptions configured) =>
        string.IsNullOrEmpty(configured.Authority)
            ? $"{configured.Instance?.TrimEnd('/')}/{configured.TenantId}/v2.0"
            : configured.Authority.TrimEnd('/');

    private static void ValidateMetadataSource(List<string> failures, OpenIdConnectOptions options, string discoveryDocument)
    {
        if (options.MetadataAddress is not null && !string.Equals(options.MetadataAddress, discoveryDocument, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("OpenIdConnect MetadataAddress must be the authority's own discovery document.");
        }

        if (options.Configuration is not null)
        {
            failures.Add("OpenIdConnect Configuration must stay unset; the issuer, endpoints and signing keys come from the authority's discovery document.");
        }

        // An exact type: a subclass, or the static manager the handler builds from Configuration, could hand over any issuer and keys.
        if (options.ConfigurationManager is not ConfigurationManager<OpenIdConnectConfiguration> manager
            || manager.GetType() != typeof(ConfigurationManager<OpenIdConnectConfiguration>)
            || !string.Equals(manager.MetadataAddress, discoveryDocument, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("OpenIdConnect ConfigurationManager must be the handler's own, reading the authority's discovery document.");
        }
    }

    private void ValidateTokenChecksAreNotWidened(List<string> failures, OpenIdConnectOptions options, TokenValidationParameters parameters, string? authority)
    {
        if (parameters.ClockSkew > MaxClockSkew)
        {
            failures.Add($"OpenIdConnect TokenValidationParameters.ClockSkew must not exceed {MaxClockSkew}.");
        }

        if (!NamesOnly(options.ClientId, parameters.ValidAudience, parameters.ValidAudiences))
        {
            failures.Add("OpenIdConnect TokenValidationParameters.ValidAudience and ValidAudiences may name only the ClientId.");
        }

        // The handler adds the metadata's issuer itself; a pinned issuer may only repeat the tenant's own v2.0 issuer.
        if (!NamesOnly(authority, parameters.ValidIssuer, parameters.ValidIssuers))
        {
            failures.Add("OpenIdConnect TokenValidationParameters.ValidIssuer and ValidIssuers may name only the authority.");
        }

        // Null leaves ValidIssuer(s) and the issuer of the authority's own metadata, both pinned above. The factory caches one
        // validator per authority, so only the instance built for this authority passes.
        if (parameters.IssuerValidator is not null
            && (authority is null || !ReferenceEquals(parameters.IssuerValidator.Target, issuerValidators.GetAadIssuerValidator(options.Authority!))))
        {
            failures.Add("OpenIdConnect TokenValidationParameters.IssuerValidator must be Microsoft.Identity.Web's Entra issuer validator for this authority.");
        }

        if (parameters.IssuerSigningKey is not null || parameters.IssuerSigningKeys?.Any() == true)
        {
            failures.Add("OpenIdConnect TokenValidationParameters.IssuerSigningKey and IssuerSigningKeys must stay unset; signing keys come from the authority's metadata.");
        }

        var replacedChecks = new (string Setting, Delegate? Value)[]
        {
            (nameof(parameters.IssuerValidatorUsingConfiguration), parameters.IssuerValidatorUsingConfiguration),
            (nameof(parameters.AudienceValidator), parameters.AudienceValidator),
            (nameof(parameters.LifetimeValidator), parameters.LifetimeValidator),
            (nameof(parameters.SignatureValidator), parameters.SignatureValidator),
            (nameof(parameters.SignatureValidatorUsingConfiguration), parameters.SignatureValidatorUsingConfiguration),
            (nameof(parameters.IssuerSigningKeyResolver), parameters.IssuerSigningKeyResolver),
            (nameof(parameters.IssuerSigningKeyResolverUsingConfiguration), parameters.IssuerSigningKeyResolverUsingConfiguration),
            (nameof(parameters.TypeValidator), parameters.TypeValidator),
            (nameof(parameters.AlgorithmValidator), parameters.AlgorithmValidator),
            (nameof(parameters.TransformBeforeSignatureValidation), parameters.TransformBeforeSignatureValidation),
            (nameof(parameters.TokenReader), parameters.TokenReader),
        };
        foreach (var (setting, _) in replacedChecks.Where(check => check.Value is not null))
        {
            failures.Add($"OpenIdConnect TokenValidationParameters.{setting} must stay unset.");
        }
    }

    private static bool NamesOnly(string? allowed, string? single, IEnumerable<string>? many) =>
        (single is null || string.Equals(single, allowed, StringComparison.Ordinal))
        && (many is null || many.All(value => string.Equals(value, allowed, StringComparison.Ordinal)));

    private static void AddIfOff(List<string> failures, bool value, string setting)
    {
        if (!value)
        {
            failures.Add($"OpenIdConnect {setting} must stay true.");
        }
    }
}
