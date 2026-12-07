using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <summary>
/// What a queued run keeps so the job can rebuild the bundle: the deployment's inputs and the stack's settings. A prepared
/// deployment is never stored: only <see cref="PreparedDeployment.Prepare"/> makes one, so the job runs the gate again.
/// </summary>
internal static class PreviewDeployment
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web);

    public static string Write(DeploymentInputs inputs, StackSettings settings)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(settings);
        return JsonSerializer.Serialize(
            new Document(
                inputs.BlueprintKey,
                inputs.BlueprintVersion,
                inputs.ProjectKey,
                inputs.EnvironmentId,
                inputs.EnvironmentName,
                inputs.Scope.SubscriptionId,
                inputs.Scope.ResourceGroupName,
                inputs.RequestId,
                new Dictionary<string, string?>(inputs.Values, StringComparer.Ordinal),
                settings.ActionOnUnmanage,
                settings.DenySettingsMode,
                settings.ApplyToChildScopes,
                [.. settings.ExcludedPrincipals]),
            Format);
    }

    /// <exception cref="DomainException"><see cref="PreviewErrorCodes.DeploymentInvalid"/>, or the code of a value the inputs refuse.</exception>
    public static (DeploymentInputs Inputs, StackSettings Settings) Read(string deployment)
    {
        Document? document;
        try
        {
            document = JsonSerializer.Deserialize<Document>(deployment, Format);
        }
        catch (JsonException)
        {
            document = null;
        }

        if (document is not { BlueprintKey: not null, ProjectKey: not null, EnvironmentName: not null, ResourceGroup: not null, Values: not null, ExcludedPrincipals: not null })
        {
            throw new DomainException(PreviewErrorCodes.DeploymentInvalid, DomainErrorKind.Rule, "The preview's stored deployment can't be read.");
        }

        var inputs = new DeploymentInputs(
            document.BlueprintKey,
            document.BlueprintVersion,
            document.ProjectKey,
            document.EnvironmentId,
            document.EnvironmentName,
            ResourceGroupScope.Create(document.SubscriptionId, document.ResourceGroup),
            document.RequestId,
            document.Values);
        var settings = new StackSettings(document.ActionOnUnmanage, document.DenySettingsMode, document.ApplyToChildScopes, document.ExcludedPrincipals);
        return (inputs, settings);
    }

    private sealed record Document(
        string? BlueprintKey,
        int BlueprintVersion,
        string? ProjectKey,
        int EnvironmentId,
        string? EnvironmentName,
        Guid SubscriptionId,
        string? ResourceGroup,
        int RequestId,
        Dictionary<string, string?>? Values,
        ActionOnUnmanage ActionOnUnmanage,
        DenySettingsMode DenySettingsMode,
        bool ApplyToChildScopes,
        List<Guid>? ExcludedPrincipals);
}
