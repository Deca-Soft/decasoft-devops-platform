using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using global::Azure;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.Resources.Deployments;
using global::Azure.ResourceManager.Resources.Deployments.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;

/// <summary>
/// ARM what-if at resource group scope with validation level <c>ProviderNoRbac</c>: ARM validates fully but
/// only checks read permission on each resource, so the preview identity needs no write access
/// (https://learn.microsoft.com/cli/azure/deployment/group#az-deployment-group-what-if). Result format
/// <c>ResourceIdOnly</c> for now: property values (which could include settings) are not returned until V5
/// shows what the full payload exposes. Runs with the preview identity's own ARM client, never the inventory's.
/// </summary>
internal sealed class ArmWhatIfPreviewService([FromKeyedServices(PreviewIdentityOptions.ServiceKey)] ArmClient arm) : IPreviewService
{
    public async Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var scope = deployment.Scope;

        // A fresh name per preview: what-if keeps no deployment record, and names never collide.
        var deploymentName = $"devopsapp-preview-{Guid.NewGuid():N}";
        var deploymentId = ArmDeploymentResource.CreateResourceIdentifier(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}", deploymentName);

        WhatIfOperationResult result;
        try
        {
            var operation = await arm.GetArmDeploymentResource(deploymentId)
                .WhatIfAsync(WaitUntil.Completed, new ArmDeploymentWhatIfContent(WhatIfProperties(deployment)), cancellationToken)
                .ConfigureAwait(false);
            result = operation.Value;
        }
        catch (RequestFailedException error)
        {
            throw Refused(AzureNameCodes.TakenIn(error.GetRawResponse()?.Content) ?? error.ErrorCode);
        }
        catch (AuthenticationFailedException)
        {
            throw new PreviewFailedException(PreviewFailureCodes.IdentityUnavailable, azureErrorCode: null);
        }

        if (result.Error is not null)
        {
            throw Refused(result.Error.Code);
        }

        return new PreviewResult([.. result.Changes.Select(change => new PredictedChange(
            change.ResourceId ?? string.Empty,
            Map(change.ChangeType),
            change.UnsupportedReason))]);
    }

    internal static ArmDeploymentWhatIfProperties WhatIfProperties(PreparedDeployment deployment) => new(ArmDeploymentMode.Incremental)
    {
        Template = BinaryData.FromString(deployment.TemplateJson),
        Parameters = BinaryData.FromString(deployment.ParametersJson),
        ValidationLevel = ValidationLevel.ProviderNoRbac,
        WhatIfResultFormat = WhatIfResultFormat.ResourceIdOnly,
    };

    internal static PredictedChangeKind Map(WhatIfChangeType changeType) => changeType switch
    {
        WhatIfChangeType.Create => PredictedChangeKind.Create,
        WhatIfChangeType.Delete => PredictedChangeKind.Delete,
        WhatIfChangeType.Deploy => PredictedChangeKind.Deploy,
        WhatIfChangeType.Ignore => PredictedChangeKind.Ignore,
        WhatIfChangeType.Modify => PredictedChangeKind.Modify,
        WhatIfChangeType.NoChange => PredictedChangeKind.NoChange,
        WhatIfChangeType.Unsupported => PredictedChangeKind.Unsupported,
        _ => PredictedChangeKind.Unknown,
    };

    // Only the code, and not the Azure exception as inner: its message is untrusted and can echo template values.
    private static PreviewFailedException Refused(string? azureErrorCode) => new(PreviewFailureCodes.AzureError, azureErrorCode);
}
