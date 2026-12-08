using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

// Microsoft.Identity.Web would accept the app ID URI for a token whose own ver says 1.0, and the tenant's v1 issuer;
// the options the handler will use are checked here, so only the v2.0 issuer and the client ID GUID ever pass.
internal sealed class InternalAgentBearerOptionsValidator(IOptions<InternalAgentOptions> internalAgent) : IValidateOptions<JwtBearerOptions>
{
    private static readonly TimeSpan MaxClockSkew = TokenValidationParameters.DefaultClockSkew;

    public ValidateOptionsResult Validate(string? name, JwtBearerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (name != InternalAgentAuthentication.SchemeName)
        {
            return ValidateOptionsResult.Skip;
        }

        var settings = internalAgent.Value;
        var authority = InternalAgentAuthentication.Authority(settings.TenantId!);
        var failures = new List<string>();
        if (!string.Equals(options.Authority?.TrimEnd('/'), authority, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent Authority must be the tenant's v2.0 endpoint.");
        }

        ValidateMetadataSource(failures, options, authority + "/.well-known/openid-configuration");

        var parameters = options.TokenValidationParameters;
        AddIfOff(failures, parameters.RequireSignedTokens, "TokenValidationParameters.RequireSignedTokens");
        AddIfOff(failures, parameters.ValidateIssuer, "TokenValidationParameters.ValidateIssuer");
        AddIfOff(failures, parameters.ValidateAudience, "TokenValidationParameters.ValidateAudience");
        AddIfOff(failures, parameters.ValidateLifetime, "TokenValidationParameters.ValidateLifetime");
        AddIfOff(failures, parameters.RequireExpirationTime, "TokenValidationParameters.RequireExpirationTime");
        AddIfOff(failures, parameters.RequireAudience, "TokenValidationParameters.RequireAudience");
        AddIfOff(failures, options.RequireHttpsMetadata, "RequireHttpsMetadata");
        if (parameters.ClockSkew > MaxClockSkew)
        {
            failures.Add($"InternalAgent TokenValidationParameters.ClockSkew must not exceed {MaxClockSkew}.");
        }

        ValidateAudienceAndIssuer(failures, options, settings.Audience, authority);
        ValidateNoReplacedCheck(failures, parameters);
        ValidateClaimsAndErrors(failures, options);
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateMetadataSource(List<string> failures, JwtBearerOptions options, string discoveryDocument)
    {
        if (options.MetadataAddress is not null && !string.Equals(options.MetadataAddress, discoveryDocument, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent MetadataAddress must be the authority's own discovery document.");
        }

        if (options.Configuration is not null)
        {
            failures.Add("InternalAgent Configuration must stay unset; the issuer and signing keys come from the authority's discovery document.");
        }

        if (options.ConfigurationManager is not ConfigurationManager<OpenIdConnectConfiguration> manager
            || manager.GetType() != typeof(ConfigurationManager<OpenIdConnectConfiguration>)
            || manager.ConfigurationEventHandler is not null
            || !string.Equals(manager.MetadataAddress, discoveryDocument, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent ConfigurationManager must be the handler's own, reading the authority's discovery document.");
        }

        // Microsoft.Identity.Web copies the handler's manager here on the first request; any other would refresh other keys.
        if (options.TokenValidationParameters.ConfigurationManager is { } checks && !ReferenceEquals(checks, options.ConfigurationManager))
        {
            failures.Add("InternalAgent TokenValidationParameters.ConfigurationManager must stay unset or be the handler's ConfigurationManager.");
        }
    }

    private static void ValidateAudienceAndIssuer(List<string> failures, JwtBearerOptions options, string audience, string issuer)
    {
        var parameters = options.TokenValidationParameters;
        if (!string.Equals(parameters.ValidAudience, audience, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent TokenValidationParameters.ValidAudience must be the registration's client ID alone, never its app ID URI.");
        }

        if (parameters.ValidAudiences?.Any() == true)
        {
            failures.Add("InternalAgent TokenValidationParameters.ValidAudiences must stay empty.");
        }

        if (options.Audience is not null && !string.Equals(options.Audience, audience, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent Audience must stay unset or be the registration's client ID.");
        }

        if (!string.Equals(parameters.ValidIssuer, issuer, StringComparison.Ordinal))
        {
            failures.Add("InternalAgent TokenValidationParameters.ValidIssuer must be the tenant's v2.0 issuer.");
        }

        if (parameters.ValidIssuers?.Any() == true)
        {
            failures.Add("InternalAgent TokenValidationParameters.ValidIssuers must stay empty.");
        }
    }

    private static void ValidateNoReplacedCheck(List<string> failures, TokenValidationParameters parameters)
    {
        if (parameters.IssuerSigningKey is not null || parameters.IssuerSigningKeys?.Any() == true)
        {
            failures.Add("InternalAgent TokenValidationParameters.IssuerSigningKey and IssuerSigningKeys must stay unset; signing keys come from the authority's metadata.");
        }

        // The issuer validator too: Microsoft.Identity.Web's accepts the tenant's v1 issuer, so the pinned ValidIssuer decides alone.
        var replacedChecks = new (string Setting, Delegate? Value)[]
        {
            (nameof(parameters.IssuerValidator), parameters.IssuerValidator),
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
            failures.Add($"InternalAgent TokenValidationParameters.{setting} must stay unset.");
        }
    }

    private static void ValidateClaimsAndErrors(List<string> failures, JwtBearerOptions options)
    {
        if (options.MapInboundClaims)
        {
            failures.Add("InternalAgent MapInboundClaims must be false: the policy reads roles, oid, scp, azp and idtyp by their token names.");
        }

        if (options.TokenValidationParameters.RoleClaimType != InternalAgentAuthentication.RoleClaimType)
        {
            failures.Add("InternalAgent TokenValidationParameters.RoleClaimType must be 'roles'.");
        }

        if (options.IncludeErrorDetails)
        {
            failures.Add("InternalAgent IncludeErrorDetails must be false: a refusal's reason stays out of WWW-Authenticate.");
        }

        if (options.UseSecurityTokenValidators)
        {
            failures.Add("InternalAgent UseSecurityTokenValidators must be false.");
        }

        if (options.TokenHandlers is not [JsonWebTokenHandler { MapInboundClaims: false } handler] || handler.GetType() != typeof(JsonWebTokenHandler))
        {
            failures.Add("InternalAgent TokenHandlers must be ASP.NET Core's single JsonWebTokenHandler, with MapInboundClaims false.");
        }
    }

    private static void AddIfOff(List<string> failures, bool value, string setting)
    {
        if (!value)
        {
            failures.Add($"InternalAgent {setting} must stay true.");
        }
    }
}
