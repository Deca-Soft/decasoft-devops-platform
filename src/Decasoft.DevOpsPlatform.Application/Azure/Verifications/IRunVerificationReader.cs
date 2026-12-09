using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Azure.Verifications;

/// <summary>
/// Reads Azure for a verification after a run, and the stack for a preview whose stack deletes what it no longer has, with the
/// preview identity's client: read access plus the what-if action, never write access (docs/16 V5). Only reads: it never changes Azure.
/// </summary>
public interface IRunVerificationReader
{
    /// <returns>The stack's state and the resources it applied and failed to apply; null when the group has no stack of that name.</returns>
    /// <exception cref="VerificationFailedException">Azure refused the read, or the preview identity could not sign in.</exception>
    Task<StackReading?> ReadStackAsync(ResourceGroupScope scope, StackName stackName, CancellationToken cancellationToken);

    /// <summary>
    /// What-if with full resource payloads, so a Modify's property changes are known. Only each property's path and change type
    /// come back, never its value.
    /// </summary>
    /// <param name="deployment">As <see cref="PreparedDeployment.Prepare"/> built it, like a preview's.</param>
    /// <exception cref="VerificationFailedException">Azure refused the what-if, or the preview identity could not sign in.</exception>
    Task<IReadOnlyList<ComparedChange>> CompareAsync(PreparedDeployment deployment, CancellationToken cancellationToken);
}

/// <summary>A verification that could not read Azure. Codes only: it never wraps the Azure exception, whose message is untrusted.</summary>
public sealed class VerificationFailedException : Exception
{
    public VerificationFailedException()
        : this(VerificationFailureCodes.Error)
    {
    }

    public VerificationFailedException(string failureCode)
        : this(failureCode, azureErrorCode: null)
    {
    }

    /// <param name="innerException">Ignored: an Azure exception's message would come along with it.</param>
    public VerificationFailedException(string failureCode, Exception innerException)
        : this(failureCode, azureErrorCode: null)
    {
        _ = innerException;
    }

    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code.</param>
    public VerificationFailedException(string failureCode, string? azureErrorCode)
        : base($"The verification could not read Azure: {failureCode}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureCode = failureCode;
        AzureErrorCode = PreviewRun.AzureErrorCodeOrNull(azureErrorCode);
    }

    /// <summary>One of <see cref="VerificationFailureCodes"/>.</summary>
    public string FailureCode { get; }

    public string? AzureErrorCode { get; }
}
