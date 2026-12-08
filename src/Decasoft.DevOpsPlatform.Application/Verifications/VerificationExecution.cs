using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <summary>The job's Azure step of a verification: no database. Job-only: it takes no authorizer, and no page runs it.</summary>
public sealed class VerificationExecution(TemplateGate gate, IRunVerificationReader reader)
{
    /// <summary>
    /// Rebuilds the approved version's deployment, the one its scripts were built from, through the gate, and reads Azure only
    /// when it still hashes to the run's bundle: the stack the scripts created, then a what-if in the scope where it ran.
    /// </summary>
    /// <exception cref="VerificationFailedException">
    /// <see cref="VerificationFailureCodes.DeploymentUnavailable"/>, <see cref="VerificationFailureCodes.BundleChanged"/>, or the reader's failure.
    /// </exception>
    public async Task<VerificationReading> RunAsync(ClaimedVerification claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        if (claimed.Deployment is null)
        {
            throw new VerificationFailedException(VerificationFailureCodes.DeploymentUnavailable);
        }

        var (inputs, settings) = PreviewDeployment.Read(claimed.Deployment);
        var deployment = PreparedDeployment.Prepare(gate, inputs);
        if (!string.Equals(ApprovalBundle.Create(deployment, settings, DeploymentScriptGenerator.Version).Sha256, claimed.BundleHash, StringComparison.Ordinal))
        {
            throw new VerificationFailedException(VerificationFailureCodes.BundleChanged);
        }

        var stack = await reader.ReadStackAsync(deployment.Scope, deployment.StackName, cancellationToken).ConfigureAwait(false);
        var changes = await reader.CompareAsync(deployment, cancellationToken).ConfigureAwait(false);
        return new VerificationReading(changes, stack);
    }
}
