using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <summary>The job's Azure step: no database. Job-only: it takes no authorizer, and no page runs it.</summary>
public sealed class PreviewExecution(TemplateGate gate, IPreviewService preview)
{
    /// <summary>
    /// Rebuilds the deployment through the gate and the secret scanner, and previews it only when its bundle still hashes to
    /// the run's: a changed template, generator or stored input never reaches Azure under the version's hash.
    /// </summary>
    /// <exception cref="PreviewFailedException"><see cref="PreviewFailureCodes.BundleChanged"/>, or the preview's own failure.</exception>
    public Task<PreviewResult> RunAsync(ClaimedPreview claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        var (inputs, settings) = PreviewDeployment.Read(claimed.Deployment);
        var deployment = PreparedDeployment.Prepare(gate, inputs);
        if (!string.Equals(ApprovalBundle.Create(deployment, settings, DeploymentScriptGenerator.Version).Sha256, claimed.BundleHash, StringComparison.Ordinal))
        {
            throw new PreviewFailedException(PreviewFailureCodes.BundleChanged, azureErrorCode: null);
        }

        return preview.PreviewAsync(deployment, cancellationToken);
    }
}
