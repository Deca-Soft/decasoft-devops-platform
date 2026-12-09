using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;

/// <summary>
/// The identity a platform run deploys with (DOP-170, docs/07 §9): the platform's only write identity, never the inventory's or the
/// preview's, except <see cref="PreviewCredentialKind.AzureCli"/> in Development, where runs, previews' reads and the inventory may all
/// be the developer. Unset, Run refuses as <c>platform_runs.identity_unavailable</c> before Azure is reached. Its role is granted by the
/// setup step (docs/24), never by the platform execution switch; with AzureCli, runs carry the developer's own roles.
/// </summary>
public sealed class ExecutionIdentityOptions : WorkloadIdentityOptions
{
    public const string SectionName = "Azure:Execution";

    public const string ServiceKey = "execution";

    internal override string Section => SectionName;

    internal override string Name => "execution";
}

/// <summary>
/// Fails the host at start when the execution identity is incomplete, or is the inventory's or the preview's identity; AzureCli, which
/// takes no client ID, is the developer and may be the inventory's sign-in too.
/// </summary>
internal sealed class ExecutionIdentityOptionsValidator(IOptions<AzureAdapterOptions> adapter, IConfiguration configuration) : IValidateOptions<ExecutionIdentityOptions>
{
    // The preview's client ID as configured, not through its options: those validate on their own, and a refusal there would be
    // reported a second time here.
    public ValidateOptionsResult Validate(string? name, ExecutionIdentityOptions options) =>
        WorkloadIdentityRules.Validate(
            options,
            adapter.Value.ClientId,
            [(PreviewIdentityOptions.SectionName, configuration.GetValue<Guid>($"{PreviewIdentityOptions.SectionName}:ClientId"))],
            allowsAzureCli: true);
}
