using System.ClientModel.Primitives;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Azure;
using Decasoft.DevOpsPlatform.Application.Azure.Executions;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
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
/// Sends the bundle's deployment stack at resource group scope, as the execution identity's own ARM client, and reads it back
/// (https://learn.microsoft.com/azure/azure-resource-manager/bicep/deployment-stacks). The stack takes the bundle's template,
/// parameters, action on unmanage and deny settings as they were hashed, the same values the approved scripts pass to
/// <c>az stack group create</c>, plus a tag naming the run, so a job that restarts finds the deployment it sent instead of sending it
/// again. Only Azure's error code leaves this class: its message is untrusted and can echo template values.
/// </summary>
internal sealed partial class ArmDeploymentStackExecutor(
    [FromKeyedServices(ExecutionIdentityOptions.ServiceKey)] ArmClient arm,
    [FromKeyedServices(ExecutionIdentityOptions.ServiceKey)] TokenCredential credential,
    ILogger<ArmDeploymentStackExecutor> logger) : IDeploymentExecutor
{
    /// <summary>The stack's tag that names the platform run whose deployment it holds.</summary>
    public const string RunTag = "devopsapp-platform-run";

    private const int NotFound = 404;
    private const int RequestTimeout = 408;
    private const int TooManyRequests = 429;

    private static readonly TokenRequestContext ArmToken = new(["https://management.azure.com/.default"]);

    public async Task CheckSignInAsync(CancellationToken cancellationToken)
    {
        try
        {
            await credential.GetTokenAsync(ArmToken, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationFailedException error)
        {
            LogSignInFailed(logger, error.GetType().Name);
            throw new ExecutionFailedException(PlatformRunCodes.IdentityUnavailable, azureErrorCode: null);
        }
    }

    public async Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        try
        {
            await arm.GetDeploymentStacks(GroupOf(bundle.Scope))
                .CreateOrUpdateAsync(WaitUntil.Started, bundle.StackName.Value, StackData(bundle, runKey), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RequestFailedException error)
        {
            var code = PreviewRun.AzureErrorCodeOrNull(error.ErrorCode);
            LogNotStarted(logger, bundle.StackName.Value, error.Status, code);
            throw new ExecutionFailedException(Refusal(error.Status), code);
        }
        catch (AuthenticationFailedException)
        {
            throw new ExecutionFailedException(PlatformRunCodes.IdentityUnavailable, azureErrorCode: null);
        }
    }

    public async Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        DeploymentStackData stack;
        try
        {
            stack = (await arm.GetDeploymentStackAsync(GroupOf(target.Scope), target.StackName.Value, cancellationToken).ConfigureAwait(false)).Value.Data;
        }
        catch (RequestFailedException error) when (error.Status == NotFound)
        {
            return null;
        }
        catch (RequestFailedException error)
        {
            throw new ExecutionFailedException(Refusal(error.Status), PreviewRun.AzureErrorCodeOrNull(error.ErrorCode));
        }
        catch (AuthenticationFailedException)
        {
            throw new ExecutionFailedException(PlatformRunCodes.IdentityUnavailable, azureErrorCode: null);
        }

        return Progress(stack, runKey);
    }

    internal static DeploymentProgress? Progress(DeploymentStackData stack, Guid runKey) =>
        stack.Tags.TryGetValue(RunTag, out var tagged) && Guid.TryParse(tagged, out var key) && key == runKey
            ? new DeploymentProgress(PreviewRun.AzureErrorCodeOrNull(stack.ProvisioningState?.ToString()), PreviewRun.AzureErrorCodeOrNull(stack.Error?.Code))
            : null;

    // A 4xx answers the request itself, before Azure starts a deployment, and the client never resends (ClientOptions), so it
    // changed nothing. A timeout or a throttle may pass on its own, and anything else may have been accepted.
    internal static string Refusal(int status) =>
        status is >= 400 and < 500 and not RequestTimeout and not TooManyRequests ? PlatformRunCodes.AzureRefused : PlatformRunCodes.AzureUnavailable;

    /// <summary>
    /// The execution client's options: no retries, so a PUT goes once and a 4xx answers that one send
    /// (https://learn.microsoft.com/dotnet/api/azure.core.retryoptions.maxretries).
    /// </summary>
    internal static ArmClientOptions ClientOptions()
    {
        var options = new ArmClientOptions();
        options.Retry.MaxRetries = 0;
        return options;
    }

    internal static DeploymentStackData StackData(ApprovalBundle bundle, Guid runKey)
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
        data.Tags.Add(RunTag, runKey.ToString("D"));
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

    // The values the approved scripts pass as --action-on-unmanage: deleteResources deletes resources and detaches groups.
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

    private static ResourceIdentifier GroupOf(ResourceGroupScope scope) =>
        new($"/subscriptions/{scope.SubscriptionId}/resourceGroups/{scope.ResourceGroupName}");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Azure did not start the deployment of stack {StackName}: status {Status}, Azure code {AzureErrorCode}.")]
    private static partial void LogNotStarted(ILogger logger, string stackName, int status, string? azureErrorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The execution identity could not get a token: {ErrorType}.")]
    private static partial void LogSignInFailed(ILogger logger, string errorType);
}
