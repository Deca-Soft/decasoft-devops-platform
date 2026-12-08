using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;
using Decasoft.DevOpsPlatform.Infrastructure.Azure.Previews;
using global::Azure;
using global::Azure.Core;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.Resources.DeploymentStacks;
using global::Azure.ResourceManager.Resources.Deployments;
using global::Azure.ResourceManager.Resources.Deployments.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Verifications;

/// <summary>
/// The verification's reads with the preview identity's own ARM client, never the inventory's: the deployment stack
/// (<c>Microsoft.Resources/deploymentStacks/read</c>, which the preview role's <c>*/read</c> holds) and a what-if with full
/// resource payloads (https://learn.microsoft.com/azure/azure-resource-manager/templates/deploy-what-if). Of each property change
/// only the path and the change type leave this class: the payload's values can hold settings, so they are never read.
/// </summary>
internal sealed class ArmRunVerificationReader([FromKeyedServices(PreviewIdentityOptions.ServiceKey)] ArmClient arm) : IRunVerificationReader
{
    private const int NotFound = 404;

    public async Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(stackName);
        var group = new ResourceIdentifier($"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}");
        DeploymentStackData stack;
        try
        {
            var response = await arm.GetDeploymentStackAsync(group, stackName.Value, cancellationToken).ConfigureAwait(false);
            stack = response.Value.Data;
        }
        catch (RequestFailedException error) when (error.Status == NotFound)
        {
            return null;
        }
        catch (RequestFailedException error)
        {
            throw Refused(error.ErrorCode);
        }
        catch (AuthenticationFailedException)
        {
            throw new VerificationFailedException(VerificationFailureCodes.IdentityUnavailable, azureErrorCode: null);
        }

        return ToReading(stack);
    }

    public async Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var scope = deployment.Scope;
        var deploymentId = ArmDeploymentResource.CreateResourceIdentifier(
            $"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}", $"devopsapp-verify-{Guid.NewGuid():N}");
        var properties = ArmWhatIfPreviewService.WhatIfProperties(deployment);
        properties.WhatIfResultFormat = WhatIfResultFormat.FullResourcePayloads;

        WhatIfOperationResult result;
        try
        {
            var operation = await arm.GetArmDeploymentResource(deploymentId)
                .WhatIfAsync(WaitUntil.Completed, new ArmDeploymentWhatIfContent(properties), cancellationToken)
                .ConfigureAwait(false);
            result = operation.Value;
        }
        catch (RequestFailedException error)
        {
            throw Refused(error.ErrorCode);
        }
        catch (AuthenticationFailedException)
        {
            throw new VerificationFailedException(VerificationFailureCodes.IdentityUnavailable, azureErrorCode: null);
        }

        return ToChanges(result);
    }

    // Diagnostics can mean what-if skipped part of the template (a nested deployment it couldn't expand), so they decide nothing.
    internal static IReadOnlyList<ComparedChange> ToChanges(WhatIfOperationResult result)
    {
        if (result.Error is not null)
        {
            throw Refused(result.Error.Code);
        }

        if (result.Diagnostics is { Count: > 0 } diagnostics)
        {
            throw new VerificationFailedException(VerificationFailureCodes.WhatIfDiagnostics, diagnostics[0].Code);
        }

        return [.. result.Changes.Select(ToChange)];
    }

    internal static ComparedChange ToChange(WhatIfChange change) => new(
        change.ResourceId ?? string.Empty,
        Map(change.ChangeType),
        [.. (change.Delta ?? []).Select(property => new ComparedProperty(property.Path ?? string.Empty, Map(property)))]);

    // What-if reports an array as changed when only its elements' formatting differs; it is a change only if an element is.
    internal static PropertyChangeKind Map(WhatIfPropertyChange property) =>
        property.PropertyChangeType == WhatIfPropertyChangeType.Array && property.Children is { Count: > 0 } children && children.All(child => Map(child) == PropertyChangeKind.NoEffect)
            ? PropertyChangeKind.NoEffect
            : Map(property.PropertyChangeType);

    internal static StackReading ToReading(DeploymentStackData stack) => new(
        stack.ProvisioningState?.ToString(),
        [
            .. (stack.Resources ?? []).Select(resource => new StackResource(resource.Id?.ToString() ?? string.Empty, StackResourceState.Applied, ErrorCode: null)),
            .. (stack.FailedResources ?? []).Select(resource => new StackResource(resource.Id?.ToString() ?? string.Empty, StackResourceState.Failed, resource.Error?.Code)),
        ]);

    internal static PropertyChangeKind Map(WhatIfPropertyChangeType changeType) => changeType switch
    {
        WhatIfPropertyChangeType.Create => PropertyChangeKind.Create,
        WhatIfPropertyChangeType.Delete => PropertyChangeKind.Delete,
        WhatIfPropertyChangeType.Array => PropertyChangeKind.Array,
        WhatIfPropertyChangeType.NoEffect => PropertyChangeKind.NoEffect,
        _ => PropertyChangeKind.Modify,
    };

    internal static PreviewChangeKind Map(WhatIfChangeType changeType) => changeType switch
    {
        WhatIfChangeType.Create => PreviewChangeKind.Create,
        WhatIfChangeType.Delete => PreviewChangeKind.Delete,
        WhatIfChangeType.Deploy => PreviewChangeKind.Deploy,
        WhatIfChangeType.Ignore => PreviewChangeKind.Ignore,
        WhatIfChangeType.Modify => PreviewChangeKind.Modify,
        WhatIfChangeType.NoChange => PreviewChangeKind.NoChange,
        WhatIfChangeType.Unsupported => PreviewChangeKind.Unsupported,
        _ => PreviewChangeKind.Unknown,
    };

    // Only the code, and not the Azure exception as inner: its message is untrusted and can echo template values.
    private static VerificationFailedException Refused(string? azureErrorCode) => new(VerificationFailureCodes.AzureError, azureErrorCode);
}
