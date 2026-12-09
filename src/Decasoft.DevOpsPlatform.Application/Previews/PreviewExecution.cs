using Decasoft.DevOpsPlatform.Application.Azure.Previews;
using Decasoft.DevOpsPlatform.Application.Azure.Verifications;
using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Previews;

/// <summary>
/// A preview's Azure step: no database, and no authorizer. The preview job runs it, and so does Run (DOP-170) after its own checks;
/// no page calls it.
/// </summary>
public sealed class PreviewExecution(TemplateGate gate, IPreviewService preview, IRunVerificationReader stacks)
{
    private const string Providers = "/providers/";

    /// <summary>
    /// Rebuilds the deployment through the gate and the secret scanner, and previews it only when its bundle still hashes to
    /// the run's: a changed template, generator or stored input never reaches Azure under the version's hash. A stack that
    /// deletes what it no longer has is read too, so the preview shows each of those deletes.
    /// </summary>
    /// <exception cref="PreviewFailedException">
    /// <see cref="PreviewFailureCodes.BundleChanged"/>; <see cref="PreviewFailureCodes.DeletesWhatTheBlueprintKeeps"/>; or the
    /// preview's or the stack read's own failure.
    /// </exception>
    public async Task<PreviewResult> RunAsync(ClaimedPreview claimed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claimed);
        var (inputs, settings) = PreviewDeployment.Read(claimed.Deployment);
        var deployment = PreparedDeployment.Prepare(gate, inputs);
        if (!string.Equals(ApprovalBundle.Create(deployment, settings, DeploymentScriptGenerator.Version).Sha256, claimed.BundleHash, StringComparison.Ordinal))
        {
            throw new PreviewFailedException(PreviewFailureCodes.BundleChanged, azureErrorCode: null);
        }

        return await PreviewAsync(deployment, settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The what-if of a deployment already prepared and hashed, with the deletes of a stack that deletes; Run's fresh preview (DOP-170).</summary>
    /// <exception cref="PreviewFailedException">
    /// <see cref="PreviewFailureCodes.DeletesWhatTheBlueprintKeeps"/>, or the preview's or the stack read's own failure.
    /// </exception>
    public async Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, StackSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        ArgumentNullException.ThrowIfNull(settings);
        var result = await preview.PreviewAsync(deployment, cancellationToken).ConfigureAwait(false);
        return settings.ActionOnUnmanage == ActionOnUnmanage.DetachAll ? result : await WithDeletesAsync(deployment, result, cancellationToken).ConfigureAwait(false);
    }

    // The resource group what-if never shows what a stack deletes (docs/08-review C11): each resource the stack holds that the
    // template no longer deploys is deleted, whether the what-if lists it as Ignore or not at all.
    private async Task<PreviewResult> WithDeletesAsync(PreparedDeployment deployment, PreviewResult result, CancellationToken cancellationToken)
    {
        StackReading? stack;
        try
        {
            stack = await stacks.ReadStackAsync(deployment.Scope, deployment.StackName, cancellationToken).ConfigureAwait(false);
        }
        catch (VerificationFailedException error)
        {
            var code = error.FailureCode == VerificationFailureCodes.IdentityUnavailable ? PreviewFailureCodes.IdentityUnavailable : PreviewFailureCodes.AzureError;
            throw new PreviewFailedException(code, error.AzureErrorCode);
        }

        if (stack is null)
        {
            return result;
        }

        var deployed = result.Changes.Where(change => change.Kind != PredictedChangeKind.Ignore).Select(change => change.ResourceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deleted = stack.Resources.Select(resource => resource.ResourceId).Where(id => !deployed.Contains(id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (deleted.Any(id => !deployment.Blueprint.DeletedWhenRemoved.Contains(TypeOf(id), StringComparer.OrdinalIgnoreCase)))
        {
            throw new PreviewFailedException(PreviewFailureCodes.DeletesWhatTheBlueprintKeeps, azureErrorCode: null);
        }

        return new PreviewResult(
        [
            .. result.Changes.Where(change => !deleted.Contains(change.ResourceId)),
            .. deleted.Select(id => new PredictedChange(id, PredictedChangeKind.Delete, UnsupportedReason: null)),
        ]);
    }

    // ".../providers/Microsoft.Sql/servers/s/firewallRules/r" is of type "Microsoft.Sql/servers/firewallRules".
    private static string TypeOf(string resourceId)
    {
        var start = resourceId.LastIndexOf(Providers, StringComparison.OrdinalIgnoreCase);
        return start < 0 ? string.Empty : string.Join('/', resourceId[(start + Providers.Length)..].Split('/').Where((_, index) => index == 0 || index % 2 == 1));
    }
}
