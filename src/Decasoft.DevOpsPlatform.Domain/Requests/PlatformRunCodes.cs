namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>The stable codes of a platform run (DOP-170): why Run refused, and what the deployment answered.</summary>
public static class PlatformRunCodes
{
    /// <summary>The platform execution switch is off: nothing runs, approved requests included.</summary>
    public const string ExecutionOff = "platform_runs.execution_off";

    /// <summary>The bundle rebuilt for the run no longer hashes to the approved version's: it needs a new version and approval.</summary>
    public const string BundleChanged = "platform_runs.bundle_changed";

    /// <summary>A resource the approved preview creates exists now: it needs a new preview and approval.</summary>
    public const string ResourceExists = "platform_runs.resource_exists";

    /// <summary>Azure's what-if now differs from the approved preview: other resources, or another change to one.</summary>
    public const string AzureChanged = "platform_runs.azure_changed";

    /// <summary>The check before the run could not run or not finish (invariant 16): nothing ran.</summary>
    public const string CouldNotCheck = "platform_runs.could_not_check";

    /// <summary>The version's latest preview is not the succeeded one its approval saw, so there is nothing to compare with.</summary>
    public const string ApprovedPreviewMissing = "platform_runs.approved_preview_missing";

    /// <summary>The deployment finished and Azure reported success; the verification after it decides Verified or Failed.</summary>
    public const string Succeeded = "platform_runs.succeeded";

    /// <summary>Azure refused or failed the deployment; what it holds now is for the verification to say.</summary>
    public const string DeploymentFailed = "platform_runs.deployment_failed";

    /// <summary>The execution identity could not sign in, or is not configured: Azure was not reached.</summary>
    public const string IdentityUnavailable = "platform_runs.identity_unavailable";
}
