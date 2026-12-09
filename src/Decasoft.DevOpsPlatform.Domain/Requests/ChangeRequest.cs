using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Projects;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

public static class ChangeRequestErrorCodes
{
    public const string VersionConflict = "change_requests.version_conflict";
    public const string CreationKeyRequired = "change_requests.creation_key_required";
    public const string ReferenceInvalid = "change_requests.reference_invalid";
    public const string NotAllowedInStatus = "change_requests.not_allowed_in_status";
    public const string ApproverIsRequester = "change_requests.approver_is_requester";
    public const string BundleHashInvalid = "change_requests.bundle_hash_invalid";
    public const string BundleChanged = "change_requests.bundle_changed";
    public const string NoVersion = "change_requests.no_version";
    public const string TooManyVersions = "change_requests.too_many_versions";
    public const string ParameterInvalid = "change_requests.parameter_invalid";
    public const string ApproverAlreadyDecided = "change_requests.approver_already_decided";
    public const string NotFound = "change_requests.not_found";
    public const string EnvironmentNotFound = "change_requests.environment_not_found";
    public const string NotRequester = "change_requests.not_requester";
    public const string StackHasOpenRequest = "change_requests.stack_has_open_request";
    public const string PreviewRequired = "change_requests.preview_required";
    public const string CreationKeyInUse = "change_requests.creation_key_in_use";
    public const string DeploymentMismatch = "change_requests.deployment_mismatch";
    public const string KeptValueChanged = "change_requests.kept_value_changed";
    public const string ScriptsChanged = "change_requests.scripts_changed";
    public const string ReasonRequired = "change_requests.reason_required";
    public const string ReasonTooLong = "change_requests.reason_too_long";
    public const string ReasonHoldsSecret = "change_requests.reason_holds_secret";
    public const string ReasonScanTooLong = "change_requests.reason_scan_too_long";
    public const string ReasonScanOutOfTime = "change_requests.reason_scan_out_of_time";
    public const string ScriptUnavailable = "change_requests.script_unavailable";
    public const string ScriptsNotApproved = "change_requests.scripts_not_approved";
    public const string DownloadTokenInvalid = "change_requests.download_token_invalid";
    public const string ApprovalsMissing = "change_requests.approvals_missing";
    public const string NotAnApprover = "change_requests.not_an_approver";
    public const string TooManyRuns = "change_requests.too_many_runs";
    public const string NewerRunOnStack = "change_requests.newer_run_on_stack";
    public const string NameInUse = "change_requests.name_in_use";
    public const string NameNotChecked = "change_requests.name_not_checked";
}

/// <summary>
/// Where a change request is (docs/18 #12). A verification after a run marks it Verified when Azure holds what was approved, or
/// Failed when it differs; Verify again turns a Failed request Verified, Retry turns it Approved and a new version turns it Draft.
/// </summary>
public enum ChangeRequestStatus
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    Rejected = 4,
    Cancelled = 5,
    Run = 6,
    Verified = 7,
    Failed = 8,
}

/// <summary>Where a request was made. The approver of a request made on the form is told that no AI check ran on it.</summary>
public enum ChangeRequestOrigin
{
    Form = 1,

    /// <summary>Saved by the requester from a draft the assistant proposed (docs/23 §6.1).</summary>
    Assistant = 2,
}

/// <summary>
/// A request to change one deployment stack (transitions: docs/18 #12). Every method raises <see cref="AuditableEntity.Version"/>,
/// so a version added meanwhile makes a concurrent approval fail on save (docs/17 "Concurrency").
/// </summary>
public sealed class ChangeRequest : AuditableEntity
{
    public const int MaxVersions = 100;

    // Production takes two approvals per version (DOP-100).
    public const int MaxDecisions = 2 * MaxVersions;

    public const int ListMaxCount = 200;

    /// <summary>The statuses that hold the stack: at most one request per stack is in one of them.</summary>
    public static readonly IReadOnlyList<ChangeRequestStatus> OpenStatuses =
        [ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved];

    private readonly List<ChangeRequestVersion> _versions = [];
    private readonly List<ChangeRequestDecision> _decisions = [];
    private readonly List<ChangeRequestRun> _runs = [];

    private ChangeRequest()
    {
    }

    public Guid CreationKey { get; private set; }

    public int ProjectId { get; private set; }

    public int EnvironmentId { get; private set; }

    public string StackName { get; private set; } = string.Empty;

    /// <summary>Upper-cased <see cref="StackName"/>, what "one open request per stack" compares: Azure names ignore case.</summary>
    public string StackKey { get; private set; } = string.Empty;

    public int RequesterUserId { get; private set; }

    public ChangeRequestStatus Status { get; private set; }

    public ChangeRequestOrigin Origin { get; private set; }

    /// <summary>
    /// Who gave the latest version its first approval while the environment was production; set only while that approval
    /// waits for the second, which this person can't give.
    /// </summary>
    public int? FirstApproverUserId { get; private set; }

    /// <summary>How many versions the request has; the latest is this number.</summary>
    public int VersionCount { get; private set; }

    /// <summary>The latest version's bundle hash; what a decision is bound to.</summary>
    public string? LatestBundleHash { get; private set; }

    public IReadOnlyCollection<ChangeRequestVersion> Versions => _versions;

    /// <summary>How many attempts the latest version has: those marked as run, and one a Retry added that waits to be marked.</summary>
    public int LatestVersionRuns { get; private set; }

    public IReadOnlyCollection<ChangeRequestDecision> Decisions => _decisions;

    public IReadOnlyCollection<ChangeRequestRun> Runs => _runs;

    public static string StackKeyOf(StackName stackName)
    {
        ArgumentNullException.ThrowIfNull(stackName);
        return stackName.Value.ToUpperInvariant();
    }

    /// <param name="project">The saved project: its id and its key, which names the stack (docs/06), come from the one row.</param>
    public static ChangeRequest Create(
        Guid creationKey, Project project, int environmentId, string blueprintKey, string instanceName, int requesterUserId, ChangeRequestOrigin origin = ChangeRequestOrigin.Form)
    {
        ArgumentNullException.ThrowIfNull(project);
        RequireKey(creationKey);
        if (project.Id < 1 || environmentId < 1 || requesterUserId < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A change request needs a project, an environment and a requester.");
        }

        var stackName = Deployments.StackName.For(project.Key, environmentId, blueprintKey, instanceName);
        return new ChangeRequest
        {
            CreationKey = creationKey,
            ProjectId = project.Id,
            EnvironmentId = environmentId,
            StackName = stackName.Value,
            StackKey = StackKeyOf(stackName),
            RequesterUserId = requesterUserId,
            Status = ChangeRequestStatus.Draft,
            Origin = Enum.IsDefined(origin) ? origin : throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A change request needs a known origin."),
        };
    }

    public static DomainException NotFoundError() =>
        new(ChangeRequestErrorCodes.NotFound, DomainErrorKind.NotFound, "The change request doesn't exist.");

    /// <summary>The same answer for an environment that doesn't exist, one the user doesn't see and one removed meanwhile.</summary>
    public static DomainException EnvironmentNotFoundError() =>
        new(ChangeRequestErrorCodes.EnvironmentNotFound, DomainErrorKind.NotFound, "The environment doesn't exist.");

    /// <param name="creationKey">The command's key: a retried command finds the version its first attempt wrote.</param>
    /// <remarks>
    /// Needs every version loaded when the request is approved, to mark the approved one superseded; it refuses to guess. From
    /// Failed it is Fix as new version: the request holds its stack again, which the caller checks is free first.
    /// </remarks>
    public ChangeRequestVersion AddVersion(int expectedVersion, Guid creationKey, int authorUserId, string bundleHash, IReadOnlyList<ParameterSource> parameters, DateTimeOffset createdAtUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved, ChangeRequestStatus.Failed);
        if (VersionCount >= MaxVersions)
        {
            throw new DomainException(ChangeRequestErrorCodes.TooManyVersions, DomainErrorKind.Rule, $"A change request has at most {MaxVersions} versions; start a new request.");
        }

        var version = ChangeRequestVersion.Create(Id, creationKey, VersionCount + 1, authorUserId, bundleHash, parameters, createdAtUtc);
        if (Status == ChangeRequestStatus.Approved)
        {
            if (_versions.Count != VersionCount)
            {
                throw new InvalidOperationException("The request's versions are not loaded: the approved version can't be marked superseded.");
            }

            _versions.Single(v => v.Number == VersionCount).Supersede(version.CreatedAtUtc);
        }

        _versions.Add(version);
        VersionCount = version.Number;
        LatestBundleHash = version.BundleHash;
        LatestVersionRuns = 0;
        Status = ChangeRequestStatus.Draft;
        FirstApproverUserId = null;
        Touch();
        return version;
    }

    public void Submit(int expectedVersion)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Draft);
        if (VersionCount == 0)
        {
            throw new DomainException(ChangeRequestErrorCodes.NoVersion, DomainErrorKind.Rule, "A change request needs a version before it is submitted.");
        }

        Status = ChangeRequestStatus.Submitted;
        Touch();
    }

    /// <param name="bundleHash">The hash the approver was shown; it must still be the latest version's.</param>
    /// <param name="isProduction">
    /// Whether the environment is production now, at the decision: then the latest version needs a second approval by another
    /// approver, and the first leaves the request submitted.
    /// </param>
    public ChangeRequestDecision Approve(int expectedVersion, Guid creationKey, int approverUserId, string bundleHash, bool isProduction, DateTimeOffset decidedAtUtc) =>
        Decide(expectedVersion, creationKey, ChangeRequestOutcome.Approved, approverUserId, bundleHash, isProduction, decidedAtUtc);

    /// <param name="bundleHash">The hash the approver was shown; it must still be the latest version's.</param>
    /// <param name="isProduction">Whether the environment is production now; the decision records it.</param>
    public ChangeRequestDecision Reject(int expectedVersion, Guid creationKey, int approverUserId, string bundleHash, bool isProduction, DateTimeOffset decidedAtUtc) =>
        Decide(expectedVersion, creationKey, ChangeRequestOutcome.Rejected, approverUserId, bundleHash, isProduction, decidedAtUtc);

    /// <summary>
    /// Stage 1: a person records that the approved version was run by hand. A run request frees its stack. After a Retry it marks
    /// the attempt the Retry added, which needs the request's runs loaded; it refuses to guess.
    /// </summary>
    /// <param name="creationKey">The command's key, which a version's first run carries.</param>
    /// <param name="approvals">How many approvers approved the latest version.</param>
    /// <param name="isProduction">
    /// Whether the environment is production now, at the run: then the version needs two approvals, otherwise one (docs/18 #12).
    /// </param>
    public ChangeRequestRun MarkRun(int expectedVersion, Guid creationKey, int markedByUserId, int approvals, bool isProduction, DateTimeOffset markedAtUtc) =>
        Run(ChangeRequestRunKind.Manual, expectedVersion, creationKey, markedByUserId, approvals, isProduction, markedAtUtc);

    /// <summary>
    /// Phase 3 (DOP-170): an Admin who approved the version pressed Run, and the platform queues its deployment. The request is in
    /// Run before Azure is called, so a second press is refused while the first deploys; the run's end, or the verification after
    /// it, decides what follows.
    /// </summary>
    /// <param name="approvals">How many approvers approved the latest version.</param>
    /// <param name="isProduction">Whether the environment is production now, at the run (docs/18 #12).</param>
    public ChangeRequestRun StartPlatformRun(int expectedVersion, Guid creationKey, int runByUserId, int approvals, bool isProduction, DateTimeOffset startedAtUtc) =>
        Run(ChangeRequestRunKind.Platform, expectedVersion, creationKey, runByUserId, approvals, isProduction, startedAtUtc);

    /// <summary>
    /// A platform run that reached nothing in Azure (<see cref="PlatformRunCodes.LeftAzureUnchanged"/>): its attempt reads as not run
    /// again and the request as approved, so Run and Mark as run are offered again. Needs the request's runs loaded.
    /// </summary>
    public void ReturnUnrun(int expectedVersion)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Run);
        var run = _runs.SingleOrDefault(r => r.VersionNumber == VersionCount && r.Attempt == LatestVersionRuns && r.Kind == ChangeRequestRunKind.Platform)
            ?? throw new InvalidOperationException("The platform run's attempt is not loaded.");
        run.Unmark();
        Status = ChangeRequestStatus.Approved;
        Touch();
    }

    private ChangeRequestRun Run(ChangeRequestRunKind kind, int expectedVersion, Guid creationKey, int markedByUserId, int approvals, bool isProduction, DateTimeOffset markedAtUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Approved);
        RequireKey(creationKey);
        if (markedByUserId < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A run needs the person who marked it.");
        }

        RequireApprovals(approvals, isProduction);
        ChangeRequestRun run;
        if (LatestVersionRuns == 0)
        {
            run = ChangeRequestRun.Create(this, kind, creationKey, 1, markedByUserId, markedAtUtc);
            _runs.Add(run);
            LatestVersionRuns = run.Attempt;
        }
        else
        {
            run = _runs.SingleOrDefault(r => r.VersionNumber == VersionCount && r.Attempt == LatestVersionRuns && r.MarkedAtUtc is null)
                ?? throw new InvalidOperationException("The attempt a retry added is not loaded.");
            run.Mark(kind, markedByUserId, markedAtUtc);
        }

        Status = ChangeRequestStatus.Run;
        Touch();
        return run;
    }

    /// <summary>
    /// Retry after a failed run: the same approved version again, with no new decision. It adds the next attempt, not run yet,
    /// which Mark as run then marks. The stack, the scripts and the environment's place are the caller's checks.
    /// </summary>
    /// <param name="creationKey">The command's key, which the new attempt carries.</param>
    /// <param name="approvals">How many approvers approved the latest version.</param>
    /// <param name="isProduction">Whether the environment is production now: the approvals must still be enough for it.</param>
    public ChangeRequestRun Retry(int expectedVersion, Guid creationKey, int approvals, bool isProduction)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Failed);
        RequireKey(creationKey);
        RequireApprovals(approvals, isProduction);
        if (LatestVersionRuns >= ChangeRequestRun.MaxAttemptsPerVersion)
        {
            throw new DomainException(
                ChangeRequestErrorCodes.TooManyRuns, DomainErrorKind.Rule, $"A version runs at most {ChangeRequestRun.MaxAttemptsPerVersion} times; fix it as a new version.");
        }

        var run = ChangeRequestRun.CreateNotRun(this, creationKey, LatestVersionRuns + 1);
        _runs.Add(run);
        LatestVersionRuns = run.Attempt;
        Status = ChangeRequestStatus.Approved;
        Touch();
        return run;
    }

    /// <summary>
    /// A verification found no difference: from Run, or from Failed by Verify again after a fix by hand. Closed, like every status
    /// after Run.
    /// </summary>
    public void MarkVerified(int expectedVersion) => FinishRun(expectedVersion, ChangeRequestStatus.Verified, ChangeRequestStatus.Run, ChangeRequestStatus.Failed);

    /// <summary>
    /// A verification found differences between Azure and what was approved. The request recovers with Retry (the same version,
    /// a new attempt) or with a new version on the same request (docs/18 #12).
    /// </summary>
    public void MarkFailed(int expectedVersion) => FinishRun(expectedVersion, ChangeRequestStatus.Failed, ChangeRequestStatus.Run);

    public void Cancel(int expectedVersion)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved);
        Status = ChangeRequestStatus.Cancelled;
        FirstApproverUserId = null;
        Touch();
    }

    internal static void RequireKey(Guid creationKey)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(ChangeRequestErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A change to a change request needs a creation key.");
        }
    }

    private static void RequireApprovals(int approvals, bool isProduction)
    {
        if (approvals < (isProduction ? 2 : 1))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ApprovalsMissing, DomainErrorKind.Rule, "The approved version has fewer approvals than its environment needs now.");
        }
    }

    private ChangeRequestDecision Decide(int expectedVersion, Guid creationKey, ChangeRequestOutcome outcome, int approverUserId, string bundleHash, bool isProduction, DateTimeOffset decidedAtUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Submitted);
        RequireKey(creationKey);
        if (approverUserId == RequesterUserId)
        {
            throw new DomainException(ChangeRequestErrorCodes.ApproverIsRequester, DomainErrorKind.Forbidden, "A requester never decides on their own request.");
        }

        if (!string.Equals(bundleHash, LatestBundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.BundleChanged, DomainErrorKind.Conflict, "The request has a newer version than the one decided on.");
        }

        if (approverUserId == FirstApproverUserId)
        {
            throw new DomainException(
                ChangeRequestErrorCodes.ApproverAlreadyDecided, DomainErrorKind.Forbidden, "The second approval of a production change comes from another approver.");
        }

        var decision = ChangeRequestDecision.Create(this, creationKey, outcome, approverUserId, isProduction, decidedAtUtc);
        _decisions.Add(decision);
        if (outcome == ChangeRequestOutcome.Approved && isProduction && FirstApproverUserId is null)
        {
            FirstApproverUserId = approverUserId;
        }
        else
        {
            Status = outcome == ChangeRequestOutcome.Approved ? ChangeRequestStatus.Approved : ChangeRequestStatus.Rejected;
            FirstApproverUserId = null;
        }

        Touch();
        return decision;
    }

    private void FinishRun(int expectedVersion, ChangeRequestStatus outcome, params ReadOnlySpan<ChangeRequestStatus> from)
    {
        RequireVersion(expectedVersion);
        RequireStatus(from);
        Status = outcome;
        Touch();
    }

    private void RequireVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
        }
    }

    private void RequireStatus(params ReadOnlySpan<ChangeRequestStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, $"A change request that is {Status} can't do that.");
        }
    }
}
