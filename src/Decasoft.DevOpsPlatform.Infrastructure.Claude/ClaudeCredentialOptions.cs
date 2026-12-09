using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>How the Agents host signs in to Claude (docs/23 §8.1, §8.2; Sebs, 2026-12-08: the subscription is the default).</summary>
public enum ClaudeCredentialKind
{
    /// <summary>The unmodified <c>claude</c> CLI under the owner's own sign-in on this machine; the platform holds no credential.</summary>
    ClaudeCli,

    /// <summary>The same CLI with the owner's subscription token from <c>claude setup-token</c>, from user-secrets or Key Vault.</summary>
    ClaudeCliToken,

    /// <summary>A Claude Console API key: only once the chat is shared, which needs the spend limits of DOP-188 and DOP-189.</summary>
    ApiKey,
}

public sealed class ClaudeCredentialOptions
{
    public const string SectionName = "Claude:Credential";

    public const string SecretKey = SectionName + ":Secret";

    /// <summary>The variables the CLI would take a credential from instead of the one chosen here.</summary>
    public static readonly IReadOnlyList<string> InheritedCredentialVariables = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "CLAUDE_CODE_OAUTH_TOKEN"];

    public ClaudeCredentialKind Kind { get; set; } = ClaudeCredentialKind.ClaudeCli;

    public string? Secret { get; set; }
}

/// <summary>The start-up checks of docs/23 §8.1, each naming the setting, never its value.</summary>
public sealed class ClaudeCredentialOptionsValidator(IHostEnvironment environment, IConfiguration configuration) : IValidateOptions<ClaudeCredentialOptions>
{
    public ValidateOptionsResult Validate(string? name, ClaudeCredentialOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        var hasSecret = !string.IsNullOrEmpty(options.Secret);
        var onAppService = !string.IsNullOrEmpty(configuration["WEBSITE_SITE_NAME"]);

        if (InAppSettingsFile())
        {
            failures.Add($"{ClaudeCredentialOptions.SecretKey} is set in an appsettings file; keep it in user-secrets or a Key Vault reference.");
        }

        switch (options.Kind)
        {
            case ClaudeCredentialKind.ClaudeCli:
                if (!environment.IsDevelopment())
                {
                    failures.Add("Claude:Credential:Kind ClaudeCli is only for Development: it uses the sign-in of the person at this machine.");
                }

                if (onAppService)
                {
                    failures.Add("Claude:Credential:Kind ClaudeCli is refused on App Service (WEBSITE_SITE_NAME is set).");
                }

                if (hasSecret)
                {
                    failures.Add($"Claude:Credential:Kind ClaudeCli takes no {ClaudeCredentialOptions.SecretKey}; use ClaudeCliToken for a subscription token.");
                }

                break;
            case ClaudeCredentialKind.ClaudeCliToken:
                if (!hasSecret)
                {
                    failures.Add($"Claude:Credential:Kind ClaudeCliToken needs {ClaudeCredentialOptions.SecretKey}: the token from claude setup-token, in user-secrets or a Key Vault reference.");
                }

                break;
            case ClaudeCredentialKind.ApiKey:
                failures.Add("Claude:Credential:Kind ApiKey is refused until the chat's spend limits exist (DOP-188, DOP-189).");
                break;
            default:
                failures.Add("Claude:Credential:Kind must be ClaudeCli, ClaudeCliToken or ApiKey.");
                break;
        }

        if (onAppService)
        {
            failures.AddRange(ClaudeCredentialOptions.InheritedCredentialVariables
                .Where(variable => !string.IsNullOrEmpty(configuration[variable]))
                .Select(variable => $"{variable} is set in this App Service's environment; remove it, so it can't move billing or identity silently."));
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private bool InAppSettingsFile() =>
        configuration is IConfigurationRoot root
        && root.Providers.OfType<JsonConfigurationProvider>().Any(provider =>
            Path.GetFileName(provider.Source.Path ?? string.Empty).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
            && provider.TryGet(ClaudeCredentialOptions.SecretKey, out var value)
            && !string.IsNullOrEmpty(value));
}
