using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Azure.Executions;

/// <summary>
/// The platform's only Azure write port (DOP-170, docs/07 §9), as the execution identity: sends the bundle's deployment stack to its
/// resource group, and reads it back. Only the platform run job sends, for a run the Run command queued after its checks and its
/// audit entry; the Run command itself only checks the identity can sign in. An architecture test holds every other caller off.
/// </summary>
public interface IDeploymentExecutor
{
    /// <summary>Gets a token for Azure Resource Manager as the execution identity, and writes nothing.</summary>
    /// <exception cref="ExecutionFailedException"><see cref="PlatformRunCodes.IdentityUnavailable"/>.</exception>
    Task CheckSignInAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Creates or updates the bundle's stack, tagged with <paramref name="runKey"/>, and returns once Azure accepted it
    /// (<c>WaitUntil.Started</c>): the deployment goes on in Azure, and <see cref="ReadAsync"/> follows it.
    /// </summary>
    /// <param name="bundle">The approved bundle, rebuilt and hashed again just before: its template and parameters are what runs.</param>
    /// <exception cref="ExecutionFailedException">
    /// <see cref="PlatformRunCodes.AzureRefused"/> when Azure refused the request itself, so nothing changed;
    /// <see cref="PlatformRunCodes.IdentityUnavailable"/>; <see cref="PlatformRunCodes.AzureUnavailable"/> when Azure's answer
    /// doesn't say whether it accepted it.
    /// </exception>
    Task StartAsync(ApprovalBundle bundle, Guid runKey, CancellationToken cancellationToken);

    /// <summary>The stack as Azure holds it now: a GET, safe to repeat.</summary>
    /// <returns>Null when Azure has no such stack, or its last deployment is not <paramref name="runKey"/>'s.</returns>
    /// <exception cref="ExecutionFailedException">
    /// <see cref="PlatformRunCodes.AzureRefused"/> when Azure refused the read itself (a missing role);
    /// <see cref="PlatformRunCodes.IdentityUnavailable"/>; <see cref="PlatformRunCodes.AzureUnavailable"/> for an answer that may change.
    /// </exception>
    Task<DeploymentProgress?> ReadAsync(DeploymentStackTarget target, Guid runKey, CancellationToken cancellationToken);
}

/// <summary>Where a run's stack is: enough to read it back without rebuilding its bundle.</summary>
public sealed record DeploymentStackTarget(ResourceGroupScope Scope, Domain.Deployments.StackName StackName)
{
    public static DeploymentStackTarget Of(ApprovalBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return new DeploymentStackTarget(bundle.Scope, bundle.StackName);
    }
}

/// <param name="ProvisioningState">Azure's provisioning state of the stack, such as <c>deploying</c> or <c>succeeded</c>.</param>
/// <param name="AzureErrorCode">The stack's error code once it failed; never Azure's message.</param>
public sealed record DeploymentProgress(string? ProvisioningState, string? AzureErrorCode)
{
    // Azure's terminal stack states (DeploymentStackProvisioningState); every other state is still on its way to one of them.
    public bool Succeeded => string.Equals(ProvisioningState, "succeeded", StringComparison.OrdinalIgnoreCase);

    public bool Ended => Succeeded
        || string.Equals(ProvisioningState, "failed", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ProvisioningState, "canceled", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A platform run's call to Azure that did not go through. It carries codes only: Azure's message text is untrusted.</summary>
public sealed class ExecutionFailedException : Exception
{
    public ExecutionFailedException()
        : this(PlatformRunCodes.AzureUnavailable)
    {
    }

    public ExecutionFailedException(string failureCode)
        : this(failureCode, azureErrorCode: null)
    {
    }

    /// <param name="innerException">Ignored: an Azure exception's message would come along with it.</param>
    public ExecutionFailedException(string failureCode, Exception innerException)
        : this(failureCode, azureErrorCode: null)
    {
        _ = innerException;
    }

    public ExecutionFailedException(string failureCode, string? azureErrorCode)
        : base($"The platform run's call to Azure failed with {failureCode}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureCode = failureCode;
        AzureErrorCode = Domain.Previews.PreviewRun.AzureErrorCodeOrNull(azureErrorCode);
    }

    /// <summary><see cref="PlatformRunCodes.AzureRefused"/>, <see cref="PlatformRunCodes.IdentityUnavailable"/> or <see cref="PlatformRunCodes.AzureUnavailable"/>.</summary>
    public string FailureCode { get; }

    public string? AzureErrorCode { get; }
}
