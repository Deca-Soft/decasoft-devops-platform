using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Azure.Executions;

/// <summary>
/// The platform's only Azure write port (DOP-170, docs/07 §9): creates or updates the bundle's deployment stack in its resource
/// group, as the execution identity, and waits for it. Only <see cref="Requests.ChangeRequestPlatformRuns.RunRequestAsync"/> calls it,
/// after its checks and its audit entry; an architecture test holds every other caller off.
/// </summary>
public interface IDeploymentExecutor
{
    /// <param name="bundle">The approved bundle, rebuilt and hashed again just before: its template and parameters are what runs.</param>
    /// <exception cref="ExecutionFailedException">Azure refused or failed the deployment, or the execution identity could not sign in.</exception>
    Task DeployAsync(ApprovalBundle bundle, CancellationToken cancellationToken);
}

/// <summary>A deployment that did not succeed. It carries codes only: Azure's message text is untrusted and can echo template values.</summary>
public sealed class ExecutionFailedException : Exception
{
    public ExecutionFailedException()
        : this(PlatformRunCodes.DeploymentFailed)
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
        : base($"The deployment failed with {failureCode}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureCode = failureCode;
        AzureErrorCode = Domain.Previews.PreviewRun.AzureErrorCodeOrNull(azureErrorCode);
    }

    /// <summary><see cref="PlatformRunCodes.DeploymentFailed"/> or <see cref="PlatformRunCodes.IdentityUnavailable"/>.</summary>
    public string FailureCode { get; }

    public string? AzureErrorCode { get; }
}
