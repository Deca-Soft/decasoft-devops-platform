using System.Reflection;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.IdentityModel.Validators;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// Microsoft.Identity.Web copies most of the AzureAd section into the handler (MetadataAddress, Configuration,
// TokenValidationParameters, ...), so the options the handler will use are checked, not only the keys we read.
internal sealed class OpenIdConnectOptionsValidator(
    IHostEnvironment environment,
    IOptions<EntraSignInOptions> entra) : IValidateOptions<OpenIdConnectOptions>
{
    private static readonly TimeSpan MaxClockSkew = TokenValidationParameters.DefaultClockSkew;
    private static readonly MethodInfo EntraValidate = typeof(AadIssuerValidator).GetMethod(
        nameof(AadIssuerValidator.Validate), [typeof(string), typeof(SecurityToken), typeof(TokenValidationParameters)])!;
    private static readonly PropertyInfo? EntraAuthority = typeof(AadIssuerValidator).GetProperty("AadAuthority", BindingFlags.Instance | BindingFlags.NonPublic);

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
        ValidateNonceCheckIsInPlace(failures, options);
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

        // A subclass, a static manager or an event handler could hand over any issuer and keys. The document retriever inside
        // is private, so a custom one, or a custom Backchannel, is not caught here (docs/17 "Security patterns in code").
        if (options.ConfigurationManager is not ConfigurationManager<OpenIdConnectConfiguration> manager
            || manager.GetType() != typeof(ConfigurationManager<OpenIdConnectConfiguration>)
            || manager.ConfigurationEventHandler is not null
            || !string.Equals(manager.MetadataAddress, discoveryDocument, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("OpenIdConnect ConfigurationManager must be the handler's own, reading the authority's discovery document.");
        }
    }

    // A subclass can override ValidateNonce or TokenValidated, and an EventsType replaces Events, so each would skip the
    // host's nonce check on a redeemed code; only the outermost token-validated handler runs it first.
    private static void ValidateNonceCheckIsInPlace(List<string> failures, OpenIdConnectOptions options)
    {
        if (options.ProtocolValidator.GetType() != typeof(OpenIdConnectProtocolValidator))
        {
            failures.Add("OpenIdConnect ProtocolValidator must be OpenIdConnectProtocolValidator itself.");
        }

        if (options.EventsType is not null)
        {
            failures.Add("OpenIdConnect EventsType must stay unset.");
        }

        if (options.Events.GetType() != typeof(OpenIdConnectEvents))
        {
            failures.Add("OpenIdConnect Events must be OpenIdConnectEvents itself.");
        }
        else if (options.Events.OnTokenValidated.Target is not PlatformSignIn.RedeemedTokenNonceCheck)
        {
            failures.Add("OpenIdConnect Events.OnTokenValidated must be the host's nonce check, wrapping every other handler.");
        }
    }

    private static void ValidateTokenChecksAreNotWidened(List<string> failures, OpenIdConnectOptions options, TokenValidationParameters parameters, string? authority)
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

        if (parameters.IssuerValidator is not null && (authority is null || !IsEntraIssuerValidatorFor(parameters.IssuerValidator, authority)))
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

    // Not compared with the factory's instance: that comes from a process-wide cache other hosts replace. The validator's
    // authority is internal, so it is read by name and an unreadable one fails closed (null still means the pinned issuers).
    private static bool IsEntraIssuerValidatorFor(IssuerValidator issuerValidator, string authority) =>
        issuerValidator.Target is { } target
        && target.GetType() == typeof(AadIssuerValidator)
        && issuerValidator.Method == EntraValidate
        && EntraAuthority?.GetValue(target) is string validatorAuthority
        && string.Equals(validatorAuthority.TrimEnd('/'), authority, StringComparison.OrdinalIgnoreCase);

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
