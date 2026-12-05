using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

// Microsoft.Identity.Web copies most of the AzureAd section into the handler (MetadataAddress, Configuration,
// TokenValidationParameters, ...), so the options the handler will use are checked, not only the keys we read.
internal sealed class OpenIdConnectOptionsValidator(IHostEnvironment environment) : IValidateOptions<OpenIdConnectOptions>
{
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
        AddIfOff(failures, options.ProtocolValidator.RequireNonce, "ProtocolValidator.RequireNonce");
        AddIfOff(failures, options.ProtocolValidator.RequireState, "ProtocolValidator.RequireState");
        AddIfOff(failures, options.RequireHttpsMetadata, "RequireHttpsMetadata");

        if (!(options.ResponseType ?? string.Empty).Split(' ').Contains("code", StringComparer.Ordinal))
        {
            failures.Add("OpenIdConnect ResponseType must include 'code'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void AddIfOff(List<string> failures, bool value, string setting)
    {
        if (!value)
        {
            failures.Add($"OpenIdConnect {setting} must stay true.");
        }
    }
}
