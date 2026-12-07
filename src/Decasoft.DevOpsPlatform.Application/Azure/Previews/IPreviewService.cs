using Decasoft.DevOpsPlatform.Application.Deployments;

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
    Task<PreviewResult> PreviewAsync(PreparedDeployment deployment, CancellationToken cancellationToken);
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
