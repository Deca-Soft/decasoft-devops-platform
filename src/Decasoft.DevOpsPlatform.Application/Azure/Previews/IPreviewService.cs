namespace Decasoft.DevOpsPlatform.Application.Azure.Previews;

/// <summary>
/// Predicts what a deployment would change, without changing anything (ARM what-if). Runs with the
/// preview identity: read access plus the what-if action, never write access (docs/16 V5).
/// </summary>
public interface IPreviewService
{
    /// <param name="templateJson">
    /// Compiled ARM JSON the caller has already passed through <see cref="Blueprints.TemplateGate"/>: previewing sends it to
    /// Azure, and this port does not check it.
    /// </param>
    /// <param name="parametersJson">The <c>parameters</c> object (<c>{"name":{"value":...}}</c>), or null.</param>
    Task<PreviewResult> PreviewAsync(ResourceGroupScope scope, string templateJson, string? parametersJson, CancellationToken cancellationToken);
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
