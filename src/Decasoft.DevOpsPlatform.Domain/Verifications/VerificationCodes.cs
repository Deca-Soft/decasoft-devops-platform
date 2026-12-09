using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Domain.Verifications;

public static class VerificationErrorCodes
{
    public const string CreationKeyRequired = "verifications.creation_key_required";
    public const string ReferenceInvalid = "verifications.reference_invalid";
    public const string VersionConflict = "verifications.version_conflict";
    public const string NotAllowedInStatus = "verifications.not_allowed_in_status";
    public const string NotFound = "verifications.not_found";

    /// <summary>The database refused a second verification waiting or running for the same request.</summary>
    public const string OpenExists = "verifications.open_exists";
}

/// <summary>Why a verification could not verify, as stored. Azure's own error code, when there is one, is kept apart.</summary>
public static class VerificationFailureCodes
{
    /// <summary>Azure refused the stack read or the what-if.</summary>
    public const string AzureError = "verifications.azure_error";

    /// <summary>The preview identity could not sign in, or is not configured.</summary>
    public const string IdentityUnavailable = "verifications.identity_unavailable";

    /// <summary>Written only by the worker running the check: its own call deadline fired, or the result arrived at or after the expiry.</summary>
    public const string TimedOut = "verifications.timed_out";

    /// <summary>The deployment rebuilt for the check no longer hashes to the version's bundle hash.</summary>
    public const string BundleChanged = "verifications.bundle_changed";

    /// <summary>The version has no stored deployment to rebuild the check from.</summary>
    public const string DeploymentUnavailable = "verifications.deployment_unavailable";

    /// <summary>Azure couldn't compare a resource of the template: a Deploy, Unsupported or Unknown change.</summary>
    public const string NotComparable = "verifications.not_comparable";

    /// <summary>The deployment stack is still being deployed, so what it holds isn't final yet.</summary>
    public const string DeploymentInProgress = "verifications.deployment_in_progress";

    /// <summary>The deployment stack ended Failed or Canceled, or holds resources that failed to apply.</summary>
    public const string DeploymentFailed = "verifications.deployment_failed";

    /// <summary>Azure has no deployment stack of the request's name: the scripts didn't create it.</summary>
    public const string DeploymentNotFound = "verifications.deployment_not_found";

    /// <summary>What-if compared no resource of the template: it answered nothing, or only resources outside the request.</summary>
    public const string NothingCompared = "verifications.nothing_compared";

    /// <summary>What-if answered with diagnostics, so its comparison may be incomplete.</summary>
    public const string WhatIfDiagnostics = "verifications.what_if_diagnostics";

    public const string Error = "verifications.error";
}

/// <summary>
/// Why a verification is <see cref="VerificationStatus.NotFinished"/>: it expired before any pass finished it, or the check after a
/// platform run took its place; either way nothing was checked.
/// </summary>
public static class VerificationNotFinishedReasons
{
    public const string NotStarted = "verifications.not_started";

    public const string Interrupted = "verifications.interrupted";

    /// <summary>A platform run finished while it was open: the check queued after that run replaced it (DOP-170).</summary>
    public const string Superseded = "verifications.superseded";
}

public static class TemplateHashChecks
{
    /// <summary>Compared only once docs/16 V7 shows that a stack-created deployment exposes its template hash.</summary>
    public const string NotChecked = "verifications.template_hash_not_checked";
}

public enum VerificationStatus
{
    Queued = 1,
    Running = 2,

    /// <summary>Azure holds what the version deploys: no difference.</summary>
    Verified = 3,

    /// <summary>A resource of the template differs from what the version deploys.</summary>
    Differences = 4,

    /// <summary>The check ran and couldn't conclude: Azure refused, or couldn't compare a resource. Nothing failed because of it.</summary>
    CouldNotVerify = 5,

    NotFinished = 6,
}

/// <summary>What-if's property change types (the SDK's <c>WhatIfPropertyChangeType</c>).</summary>
public enum PropertyChangeKind
{
    Create = 1,
    Delete = 2,
    Modify = 3,
    Array = 4,
    NoEffect = 5,
}

public enum StackResourceState
{
    Applied = 1,
    Failed = 2,
}

/// <param name="Path">As Azure returned it: untrusted text. A property's value is never carried.</param>
public sealed record ComparedProperty(string Path, PropertyChangeKind Kind);

/// <param name="ResourceId">As Azure returned it: untrusted text.</param>
/// <param name="Properties">The property changes of a Modify, top level only; empty for every other kind.</param>
public sealed record ComparedChange(string ResourceId, PreviewChangeKind Kind, IReadOnlyList<ComparedProperty> Properties);

/// <param name="ErrorCode">Azure's error code for a failed resource; never its message.</param>
public sealed record StackResource(string ResourceId, StackResourceState State, string? ErrorCode);

/// <param name="ProvisioningState">As Azure returned it; kept only when it reads as a code.</param>
public sealed record StackReading(string? ProvisioningState, IReadOnlyList<StackResource> Resources);
