using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Hosts.Web.InternalAgent;

internal sealed class InternalAgentOptions
{
    public const string SectionName = "InternalAgent";

    public string? TenantId { get; set; }

    /// <summary>The internal API registration's client ID; unset, the host has no Internal Agent API.</summary>
    public string? ClientId { get; set; }

    /// <summary>The Agents host managed identity's object (principal) ID, which its tokens carry as <c>oid</c>; not its client ID.</summary>
    public string? AgentsObjectId { get; set; }

    public string? DevelopmentClientId { get; set; }

    public IList<string> DevelopmentCallerObjectIds { get; } = [];

    public bool IsEnabled => !string.IsNullOrEmpty(ClientId);

    public bool IsDevelopmentCaller => !string.IsNullOrEmpty(DevelopmentClientId);

    public string Audience => IsDevelopmentCaller ? DevelopmentClientId! : ClientId!;
}

internal sealed class InternalAgentOptionsValidator(
    IHostEnvironment environment,
    IConfiguration configuration,
    IOptions<EntraSignInOptions> signIn) : IValidateOptions<InternalAgentOptions>
{
    public ValidateOptionsResult Validate(string? name, InternalAgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        ValidateDevelopmentCaller(options, failures);
        if (!options.IsEnabled)
        {
            if (options.IsDevelopmentCaller)
            {
                failures.Add("InternalAgent:DevelopmentClientId needs InternalAgent:ClientId, which turns the Internal Agent API on.");
            }

            return Result(failures);
        }

        if (!IsNonEmptyGuid(options.ClientId))
        {
            failures.Add("InternalAgent:ClientId must be the internal API registration's client ID, a GUID, never its app ID URI.");
        }

        if (!IsNonEmptyGuid(options.TenantId) || !string.Equals(options.TenantId, SignInTenant(signIn.Value), StringComparison.OrdinalIgnoreCase))
        {
            failures.Add("InternalAgent:TenantId must be the tenant's GUID and equal AzureAd:TenantId.");
        }

        if (!options.IsDevelopmentCaller && !IsNonEmptyGuid(options.AgentsObjectId))
        {
            failures.Add("InternalAgent:AgentsObjectId must be the Agents host managed identity's object ID, a GUID.");
        }

        return Result(failures);
    }

    private void ValidateDevelopmentCaller(InternalAgentOptions options, List<string> failures)
    {
        var anySet = options.IsDevelopmentCaller || options.DevelopmentCallerObjectIds.Count > 0;
        if (!anySet)
        {
            return;
        }

        // The development registration admits a person's Azure CLI token; only a developer's own machine may accept one.
        if (!environment.IsDevelopment())
        {
            failures.Add("InternalAgent:DevelopmentClientId and InternalAgent:DevelopmentCallerObjectIds are only for Development.");
            return;
        }

        if (!string.IsNullOrEmpty(configuration["WEBSITE_SITE_NAME"]))
        {
            failures.Add("InternalAgent:DevelopmentClientId and InternalAgent:DevelopmentCallerObjectIds are refused on App Service (WEBSITE_SITE_NAME is set).");
            return;
        }

        if (!IsNonEmptyGuid(options.DevelopmentClientId))
        {
            failures.Add("InternalAgent:DevelopmentClientId must be the development registration's client ID, a GUID.");
        }

        if (options.DevelopmentCallerObjectIds.Count == 0 || !options.DevelopmentCallerObjectIds.All(IsNonEmptyGuid))
        {
            failures.Add("InternalAgent:DevelopmentCallerObjectIds must list the object ID (GUID) of every person allowed to call as a developer.");
        }
    }

    // With AzureAd:Authority (Development only, tools/LocalOidc) the tenant is the authority's GUID segment.
    private static string? SignInTenant(EntraSignInOptions entra) =>
        string.IsNullOrEmpty(entra.Authority)
            ? entra.TenantId
            : Uri.TryCreate(entra.Authority, UriKind.Absolute, out var authority) ? authority.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;

    private static bool IsNonEmptyGuid(string? value) =>
        Guid.TryParseExact(value, "D", out var guid) && guid != Guid.Empty;

    private static ValidateOptionsResult Result(List<string> failures) =>
        failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
}
