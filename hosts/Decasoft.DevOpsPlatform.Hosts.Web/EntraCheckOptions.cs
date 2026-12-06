using Decasoft.DevOpsPlatform.Infrastructure.Azure;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web;

internal sealed class EntraCheckOptions
{
    public const string SectionName = "EntraCheck";

    /// <summary>Object ID of the app's service principal (enterprise application), not the app registration's client ID.</summary>
    public Guid? ServicePrincipalId { get; set; }
}

internal sealed class EntraCheckOptionsValidator(
    IHostEnvironment environment,
    IOptions<AzureAdapterOptions> azure,
    IOptions<EntraSignInOptions> signIn) : IValidateOptions<EntraCheckOptions>
{
    public ValidateOptionsResult Validate(string? name, EntraCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.ServicePrincipalId == Guid.Empty)
        {
            return ValidateOptionsResult.Fail("EntraCheck:ServicePrincipalId must be the object ID of the app's service principal, or unset in Development.");
        }

        if (options.ServicePrincipalId is null)
        {
            // Unset turns off the check before write actions; only a developer's machine may run that way.
            return environment.IsDevelopment()
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail("EntraCheck:ServicePrincipalId is required outside Development: write actions check the account in Entra ID first.");
        }

        var credential = azure.Value;
        if (credential.Credential == AzureCredentialKind.None)
        {
            return ValidateOptionsResult.Fail("EntraCheck:ServicePrincipalId needs Azure:Credential: the check asks Microsoft Graph with the host's Azure identity.");
        }

        // A managed identity takes no tenant here; its tenant shows at run time, when the app's service principal isn't found.
        if (credential.Credential is AzureCredentialKind.AzureCli or AzureCredentialKind.CertificateFromUserStore
            && Guid.TryParse(signIn.Value.TenantId, out var signInTenant)
            && credential.TenantId != signInTenant)
        {
            return ValidateOptionsResult.Fail("Azure:TenantId must be AzureAd:TenantId while EntraCheck:ServicePrincipalId is set: Graph must answer for the tenant people sign in to.");
        }

        return ValidateOptionsResult.Success;
    }
}

internal static partial class EntraCheckStartup
{
    public static void LogIfOff(IServiceProvider services)
    {
        if (services.GetRequiredService<IOptions<EntraCheckOptions>>().Value.ServicePrincipalId is null)
        {
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(EntraCheckStartup));
            LogCheckOff(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The Entra ID account check before write actions is off: EntraCheck:ServicePrincipalId is unset (Development only).")]
    private static partial void LogCheckOff(ILogger logger);
}
