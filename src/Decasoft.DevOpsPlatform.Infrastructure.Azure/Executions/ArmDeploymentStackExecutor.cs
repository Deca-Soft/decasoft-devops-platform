using System.ClientModel.Primitives;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;
using global::Azure;
using global::Azure.Core;
using global::Azure.Identity;
using global::Azure.ResourceManager;
using global::Azure.ResourceManager.Resources.DeploymentStacks;
using global::Azure.ResourceManager.Resources.DeploymentStacks.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackActionOnUnmanage = Decasoft.DevOpsPlatform.Domain.Deployments.ActionOnUnmanage;
using StackDenyMode = Decasoft.DevOpsPlatform.Domain.Deployments.DenySettingsMode;

namespace Decasoft.DevOpsPlatform.Infrastructure.Azure.Executions;

/// <summary>
/// Creates or updates the bundle's deployment stack at resource group scope, as the execution identity's own ARM client, and
/// waits for it (https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks). The stack takes the bundle's
/// template, parameters, action on unmanage and deny settings as they were hashed, the same values the approved scripts pass to
/// <c>az stack group create</c>. Only Azure's error code leaves this class: its message is untrusted and can echo template values.
/// </summary>
internal sealed partial class ArmDeploymentStackExecutor(
    [FromKeyedServices(ExecutionIdentityOptions.ServiceKey)] ArmClient arm, ILogger<ArmDeploymentStackExecutor> logger) : IDeploymentExecutor
{
    public async Task DeployAsync(ApprovalBundle bundle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var group = new ResourceIdentifier($"/subscriptions/{bundle.Scope.SubscriptionId}/resourceGroups/{bundle.Scope.ResourceGroupName}");
        try
        {
            await arm.GetDeploymentStacks(group)
                .CreateOrUpdateAsync(WaitUntil.Completed, bundle.StackName.Value, StackData(bundle), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RequestFailedException error)
        {
            LogRefused(logger, bundle.StackName.Value, error.Status, error.ErrorCode ?? "none");
            throw new ExecutionFailedException(PlatformRunCodes.DeploymentFailed, error.ErrorCode);
        }
        catch (AuthenticationFailedException)
        {
            throw new ExecutionFailedException(PlatformRunCodes.IdentityUnavailable, azureErrorCode: null);
        }
    }

    internal static DeploymentStackData StackData(ApprovalBundle bundle)
    {
        var data = new DeploymentStackData
        {
            Template = BinaryData.FromString(bundle.TemplateJson),
            ActionOnUnmanage = Unmanage(bundle.Settings.ActionOnUnmanage),
            DenySettings = new DeploymentStackDenySettings(Deny(bundle.Settings.DenySettingsMode))
            {
                ApplyToChildScopes = bundle.Settings.ApplyToChildScopes,
            },
        };
        foreach (var principal in bundle.Settings.ExcludedPrincipals)
        {
            data.DenySettings.ExcludedPrincipals.Add(principal.ToString("D"));
        }

        using var parameters = JsonDocument.Parse(bundle.ParametersFile);
        foreach (var parameter in parameters.RootElement.GetProperty("parameters").EnumerateObject())
        {
            data.Parameters.Add(parameter.Name, ModelReaderWriter.Read<DeploymentParameterItem>(BinaryData.FromString(parameter.Value.GetRawText()))!);
        }

        return data;
    }

    // As az stack group create reads the same words (StackTokens): a resource group scope stack has no groups or management groups of its own.
    private static ActionOnUnmanage Unmanage(StackActionOnUnmanage action) => action switch
    {
        StackActionOnUnmanage.DeleteAll => new ActionOnUnmanage(UnmanageActionResourceMode.Delete)
        {
            ResourceGroups = UnmanageActionResourceGroupMode.Delete,
            ManagementGroups = UnmanageActionManagementGroupMode.Delete,
        },
        StackActionOnUnmanage.DeleteResources => new ActionOnUnmanage(UnmanageActionResourceMode.Delete)
        {
            ResourceGroups = UnmanageActionResourceGroupMode.Detach,
            ManagementGroups = UnmanageActionManagementGroupMode.Detach,
        },
        _ => new ActionOnUnmanage(UnmanageActionResourceMode.Detach)
        {
            ResourceGroups = UnmanageActionResourceGroupMode.Detach,
            ManagementGroups = UnmanageActionManagementGroupMode.Detach,
        },
    };

    private static DeploymentStackDenySettingsMode Deny(StackDenyMode mode) => mode switch
    {
        StackDenyMode.DenyDelete => DeploymentStackDenySettingsMode.DenyDelete,
        StackDenyMode.DenyWriteAndDelete => DeploymentStackDenySettingsMode.DenyWriteAndDelete,
        _ => DeploymentStackDenySettingsMode.None,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "The deployment of stack {StackName} failed: status {Status}, Azure code {AzureErrorCode}.")]
    private static partial void LogRefused(ILogger logger, string stackName, int status, string azureErrorCode);
}
