using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Application.Azure.Previews;

/// <summary>
/// Predicts what a deployment would change, without changing anything (ARM what-if). Runs with the
/// preview identity: read access plus the what-if action, never write access (docs/16 V5).
/// </summary>
public interface IPreviewService
{
    /// <param name="deployment">
    /// Previewing sends the template and parameters to Azure, so they reach it only as <see cref="PreparedDeployment.Prepare"/>
    /// built them: the gated template, the validated and scanned parameters, and the environment's scope.
    /// </param>
    /// <exception cref="PreviewFailedException">Azure refused the what-if, or the preview identity could not sign in.</exception>
    Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken);
}

/// <summary>
/// A preview that produced no result. It carries codes only and never wraps the Azure exception: Azure's message text is
/// untrusted and can echo template values.
/// </summary>
public sealed class PreviewFailedException : Exception
{
    public PreviewFailedException()
        : this(PreviewFailureCodes.Error)
    {
    }

    public PreviewFailedException(string failureCode)
        : this(failureCode, azureErrorCode: null)
    {
    }

    /// <param name="innerException">Ignored: an Azure exception's message would come along with it.</param>
    public PreviewFailedException(string failureCode, Exception innerException)
        : this(failureCode, azureErrorCode: null)
    {
        _ = innerException;
    }

    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code (<see cref="PreviewRun.AzureErrorCodeOrNull"/>).</param>
    public PreviewFailedException(string failureCode, string? azureErrorCode)
        : base($"The preview failed with {failureCode}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCode);
        FailureCode = failureCode;
        AzureErrorCode = PreviewRun.AzureErrorCodeOrNull(azureErrorCode);
    }

    /// <summary>One of <see cref="PreviewFailureCodes"/>.</summary>
    public string FailureCode { get; }

    public string? AzureErrorCode { get; }
}

/// <summary>What-if change types (https://learn.microsoft.com/azure/azure-resource-manager/templates/deploy-what-if#change-types).</summary>
public enum PredictedChangeKind
{
    Unknown,
    Create,
    Delete,
    Deploy,
    Ignore,
    Modify,
    NoChange,
    Unsupported,
}

public sealed record PredictedChange(string ResourceId, PredictedChangeKind Kind, string? UnsupportedReason);

public sealed record PreviewResult(IReadOnlyList<PredictedChange> Changes);
