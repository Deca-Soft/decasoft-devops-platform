using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// Microsoft.Identity.Web copies most of the AzureAd section into the handler (MetadataAddress, Configuration,
// TokenValidationParameters, ...), so the options the handler will use are checked, not only the keys we read.
internal sealed class OpenIdConnectOptionsValidator(IHostEnvironment environment) : IValidateOptions<OpenIdConnectOptions>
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
        if (!SignInHosts.IsAllowed(options.Authority, environment))
        {
            failures.Add($"OpenIdConnect Authority '{options.Authority}' is not an allowed sign-in host.");
        }
        else if (options.MetadataAddress is not null
            && !string.Equals(options.MetadataAddress, options.Authority.TrimEnd('/') + "/.well-known/openid-configuration", StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("OpenIdConnect MetadataAddress must be the authority's own discovery document.");
        }

        if (options.Configuration is { } configuration
            && new[] { configuration.Issuer, configuration.AuthorizationEndpoint, configuration.TokenEndpoint, configuration.EndSessionEndpoint, configuration.JwksUri }
                .Any(address => !string.IsNullOrEmpty(address) && !SignInHosts.IsAllowed(address, environment)))
        {
            failures.Add("OpenIdConnect Configuration points at a host that is not an allowed sign-in host.");
        }

        var parameters = options.TokenValidationParameters;
        AddIfOff(failures, parameters.RequireSignedTokens, "TokenValidationParameters.RequireSignedTokens");
        AddIfOff(failures, parameters.ValidateIssuer, "TokenValidationParameters.ValidateIssuer");
        AddIfOff(failures, parameters.ValidateAudience, "TokenValidationParameters.ValidateAudience");
        AddIfOff(failures, parameters.ValidateLifetime, "TokenValidationParameters.ValidateLifetime");
        AddIfOff(failures, parameters.RequireExpirationTime, "TokenValidationParameters.RequireExpirationTime");
        AddIfOff(failures, parameters.RequireAudience, "TokenValidationParameters.RequireAudience");
        ValidateTokenChecksAreNotWidened(failures, options, parameters);
        AddIfOff(failures, options.ProtocolValidator.RequireNonce, "ProtocolValidator.RequireNonce");
        AddIfOff(failures, options.ProtocolValidator.RequireState, "ProtocolValidator.RequireState");
        AddIfOff(failures, options.RequireHttpsMetadata, "RequireHttpsMetadata");

        if (!(options.ResponseType ?? string.Empty).Split(' ').Contains("code", StringComparer.Ordinal))
        {
            failures.Add("OpenIdConnect ResponseType must include 'code'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void ValidateTokenChecksAreNotWidened(List<string> failures, OpenIdConnectOptions options, TokenValidationParameters parameters)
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
        if (!NamesOnly(options.Authority?.TrimEnd('/'), parameters.ValidIssuer, parameters.ValidIssuers))
        {
            failures.Add("OpenIdConnect TokenValidationParameters.ValidIssuer and ValidIssuers may name only the authority.");
        }

        // Null falls back to ValidIssuer(s) and the metadata's issuer, both checked here.
        if (parameters.IssuerValidator is not null && parameters.IssuerValidator.Target is not AadIssuerValidator)
        {
            failures.Add("OpenIdConnect TokenValidationParameters.IssuerValidator must be Microsoft.Identity.Web's Entra issuer validator.");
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
