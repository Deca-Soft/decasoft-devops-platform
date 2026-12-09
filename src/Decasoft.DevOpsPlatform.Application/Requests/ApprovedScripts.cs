using Decasoft.DevOpsPlatform.Application.Blueprints;
using Decasoft.DevOpsPlatform.Application.Deployments;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// Builds an approved version's scripts again from the deployment its latest preview stored, and refuses them unless they still
/// hash to what was approved: the download and Retry hand out or run only what the approvers saw.
/// </summary>
public sealed class ApprovedScripts(IPreviewRunRepository previews, TemplateGate gate, DeploymentScriptGenerator generator)
{
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.ScriptUnavailable"/> when the version has no preview to build from;
    /// <see cref="ChangeRequestErrorCodes.ScriptsChanged"/> when today's scripts no longer hash to <paramref name="bundleHash"/>.
    /// </exception>
    public Task<GeneratedDeployment> RebuildAsync(int changeRequestId, int versionNumber, string bundleHash, CancellationToken cancellationToken) =>
        GenerateAsync(changeRequestId, versionNumber, bundleHash, placedFor: null, cancellationToken);

    /// <summary>The checks before an approved version runs again: its scripts, and the place they deploy to as it is now.</summary>
    /// <exception cref="DomainException">
    /// As <see cref="RebuildAsync"/>; <see cref="ChangeRequestErrorCodes.DeploymentMismatch"/> when the stored deployment is no
    /// longer for the request's stack and its environment's subscription and group: the hash still matches after a move.
    /// </exception>
    public Task RequireRunnableAsync(ChangeRequest request, ProjectEnvironment environment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        return GenerateAsync(request.Id, request.VersionCount, request.LatestBundleHash ?? string.Empty, (request, environment), cancellationToken);
    }

    // A version's hash alone can't tell: the deployment must name the request's own stack and its environment's group as it is now.
    public static bool IsFor(PreparedDeployment prepared, ChangeRequest request, ProjectEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        return prepared.EnvironmentId == request.EnvironmentId
            && environment.ProjectId == request.ProjectId
            && string.Equals(prepared.StackName.Value, request.StackName, StringComparison.Ordinal)
            && prepared.Scope.SubscriptionId == environment.SubscriptionId
            && ResourceGroupNames.Same(prepared.Scope.ResourceGroupName, environment.ResourceGroup);
    }

    public static DomainException DeploymentMismatch() =>
        new(ChangeRequestErrorCodes.DeploymentMismatch, DomainErrorKind.Conflict, "The deployment is not for the request's stack, environment and resource group as they are now.");

    private async Task<GeneratedDeployment> GenerateAsync(
        int changeRequestId, int versionNumber, string bundleHash, (ChangeRequest Request, ProjectEnvironment Environment)? placedFor, CancellationToken cancellationToken)
    {
        var stored = await previews.GetLatestForVersionAsync(changeRequestId, versionNumber, RequestPreviewProjections.Deployment, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(ChangeRequestErrorCodes.ScriptUnavailable, DomainErrorKind.Rule, "The approved version has no preview to build its scripts from.");
        var (inputs, settings) = PreviewDeployment.Read(stored.Deployment);
        var prepared = PreparedDeployment.Prepare(gate, inputs);
        var generated = generator.Generate(prepared, settings);
        if (!string.Equals(generated.Bundle.Sha256, bundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ScriptsChanged, DomainErrorKind.Conflict, "The deployment scripts changed since this version was approved; it needs a new version and approval.");
        }

        if (placedFor is { } place && !IsFor(prepared, place.Request, place.Environment))
        {
            throw DeploymentMismatch();
        }

        return generated;
    }
}
