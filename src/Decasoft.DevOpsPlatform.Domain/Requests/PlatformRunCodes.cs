namespace Decasoft.DevOpsPlatform.Domain.Requests;

/// <summary>The stable codes of a platform run (DOP-170): why Run refused, and how the run ended.</summary>
public static class PlatformRunCodes
{
    /// <summary>The platform execution switch is off: nothing runs, approved requests included.</summary>
    public const string ExecutionOff = "platform_runs.execution_off";

    /// <summary>The bundle rebuilt for the run no longer hashes to the approved version's: it needs a new version and approval.</summary>
    public const string BundleChanged = "platform_runs.bundle_changed";

    /// <summary>A resource the approved preview creates exists now: it needs a new version, preview and approval.</summary>
    public const string ResourceExists = "platform_runs.resource_exists";

    /// <summary>Azure's what-if now differs from the approved preview: other resources, or another change to one.</summary>
    public const string AzureChanged = "platform_runs.azure_changed";

    /// <summary>The fresh what-if says the version would delete a resource the blueprint keeps.</summary>
    public const string DeletesWhatTheBlueprintKeeps = "platform_runs.deletes_what_the_blueprint_keeps";

    /// <summary>The check before the run could not run or not finish (invariant 16): nothing ran.</summary>
    public const string CouldNotCheck = "platform_runs.could_not_check";

    /// <summary>The version's latest preview is not the succeeded one its approval saw, so there is nothing to compare with.</summary>
    public const string ApprovedPreviewMissing = "platform_runs.approved_preview_missing";

    /// <summary>A check of an earlier run is still waiting or running; a run now would race it.</summary>
    public const string CheckStillOpen = "platform_runs.check_still_open";

    /// <summary>A platform run of the request is queued or deploying: Verify again waits for its own check.</summary>
    public const string RunInProgress = "platform_runs.run_in_progress";

    /// <summary>The execution identity could not sign in, or is not configured: Azure was not reached.</summary>
    public const string IdentityUnavailable = "platform_runs.identity_unavailable";

    /// <summary>The deployment finished and Azure reported success; the verification after it decides Verified or Failed.</summary>
    public const string Succeeded = "platform_runs.succeeded";

    /// <summary>The deployment ran in Azure and failed or was canceled: the request is Failed, so Retry and Fix apply.</summary>
    public const string DeploymentFailed = "platform_runs.deployment_failed";

    /// <summary>Azure refused the deployment when it was sent, before changing anything: the request is approved again.</summary>
    public const string AzureRefused = "platform_runs.azure_refused";

    /// <summary>Azure didn't answer the deployment clearly (a server error or no answer): the job asks again on its next pass.</summary>
    public const string AzureUnavailable = "platform_runs.azure_unavailable";

    /// <summary>No pass took the run before it expired, so nothing reached Azure: the request is approved again.</summary>
    public const string NotStarted = "platform_runs.not_started";

    /// <summary>The job stopped following the deployment before Azure finished it: the verification after the run settles it.</summary>
    public const string ResultUnknown = "platform_runs.result_unknown";

    public const string CreationKeyRequired = "platform_runs.creation_key_required";
    public const string ReferenceInvalid = "platform_runs.reference_invalid";
    public const string VersionConflict = "platform_runs.version_conflict";
    public const string NotAllowedInStatus = "platform_runs.not_allowed_in_status";

    /// <summary>The database refused a second platform run queued or deploying for the same request.</summary>
    public const string OpenExists = "platform_runs.open_exists";

    /// <summary>Whether a run that ended so reached nothing in Azure, so the request is approved again and Run or Mark as run is offered.</summary>
    public static bool LeftAzureUnchanged(string outcome) =>
        outcome is AzureRefused or IdentityUnavailable or BundleChanged or NotStarted;
}
