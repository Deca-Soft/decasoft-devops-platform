using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Deployments;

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
}

/// <summary>
/// Where a change request is (docs/17 "Security patterns in code", docs/18 #12). Run and Verified come with the run step;
/// nothing reaches them yet.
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
}

/// <summary>
/// A request to change one deployment stack. Transitions happen only through these methods, each of which checks the
/// version the caller read and raises <see cref="AuditableEntity.Version"/>, so adding a version makes a concurrent approval
/// of the earlier one fail on save (docs/17 "Concurrency").
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>Draft</term><description>AddVersion stays Draft; Submit (with a version) to Submitted; Cancel.</description></item>
/// <item><term>Submitted</term><description>Approve or Reject (not by the requester, on the latest bundle); AddVersion back to Draft; Cancel.</description></item>
/// <item><term>Approved</term><description>AddVersion back to Draft and marks the approved version superseded; Cancel.</description></item>
/// <item><term>Rejected, Cancelled, Verified</term><description>Closed: nothing changes them.</description></item>
/// </list>
/// </remarks>
public sealed class ChangeRequest : AuditableEntity
{
    public const int MaxVersions = 100;
    public const int ListMaxCount = 200;

    /// <summary>The statuses that hold the stack: at most one request per stack is in one of them.</summary>
    public static readonly IReadOnlyList<ChangeRequestStatus> OpenStatuses =
        [ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved, ChangeRequestStatus.Run];

    private readonly List<ChangeRequestVersion> _versions = [];
    private readonly List<ChangeRequestDecision> _decisions = [];

    private ChangeRequest()
    {
    }

    public Guid CreationKey { get; private set; }

    public int ProjectId { get; private set; }

    public int EnvironmentId { get; private set; }

    public string StackName { get; private set; } = string.Empty;

    /// <summary>
    /// <see cref="StackName"/> upper-cased: Azure resource names ignore case, so two requests whose stack names differ only in
    /// case change the same stack. What "one open request per stack" compares.
    /// </summary>
    public string StackKey { get; private set; } = string.Empty;

    public int RequesterUserId { get; private set; }

    public ChangeRequestStatus Status { get; private set; }

    /// <summary>How many versions the request has; the latest is this number.</summary>
    public int VersionCount { get; private set; }

    /// <summary>The latest version's bundle hash; what a decision is bound to.</summary>
    public string? LatestBundleHash { get; private set; }

    public IReadOnlyCollection<ChangeRequestVersion> Versions => _versions;

    public IReadOnlyCollection<ChangeRequestDecision> Decisions => _decisions;

    public static string StackKeyOf(StackName stackName)
    {
        ArgumentNullException.ThrowIfNull(stackName);
        return stackName.Value.ToUpperInvariant();
    }

    public static ChangeRequest Create(Guid creationKey, int projectId, int environmentId, StackName stackName, int requesterUserId)
    {
        ArgumentNullException.ThrowIfNull(stackName);
        RequireKey(creationKey);
        if (projectId < 1 || environmentId < 1 || requesterUserId < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A change request needs a project, an environment and a requester.");
        }

        return new ChangeRequest
        {
            CreationKey = creationKey,
            ProjectId = projectId,
            EnvironmentId = environmentId,
            StackName = stackName.Value,
            StackKey = StackKeyOf(stackName),
            RequesterUserId = requesterUserId,
            Status = ChangeRequestStatus.Draft,
        };
    }

    /// <param name="creationKey">The command's key: a retried command finds the version its first attempt wrote.</param>
    /// <remarks>
    /// Needs every version loaded when the request is approved, to mark the approved one superseded; it refuses to guess.
    /// </remarks>
    public ChangeRequestVersion AddVersion(int expectedVersion, Guid creationKey, int authorUserId, string bundleHash, IReadOnlyList<ParameterSource> parameters, DateTimeOffset createdAtUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved);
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
        Status = ChangeRequestStatus.Draft;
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
    public ChangeRequestDecision Approve(int expectedVersion, Guid creationKey, int approverUserId, string bundleHash, DateTimeOffset decidedAtUtc) =>
        Decide(expectedVersion, creationKey, ChangeRequestOutcome.Approved, approverUserId, bundleHash, decidedAtUtc);

    /// <param name="bundleHash">The hash the approver was shown; it must still be the latest version's.</param>
    public ChangeRequestDecision Reject(int expectedVersion, Guid creationKey, int approverUserId, string bundleHash, DateTimeOffset decidedAtUtc) =>
        Decide(expectedVersion, creationKey, ChangeRequestOutcome.Rejected, approverUserId, bundleHash, decidedAtUtc);

    public void Cancel(int expectedVersion)
    {
        RequireVersion(expectedVersion);
        RequireStatus(ChangeRequestStatus.Draft, ChangeRequestStatus.Submitted, ChangeRequestStatus.Approved);
        Status = ChangeRequestStatus.Cancelled;
        Touch();
    }

    internal static void RequireKey(Guid creationKey)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(ChangeRequestErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A change to a change request needs a creation key.");
        }
    }

    private ChangeRequestDecision Decide(int expectedVersion, Guid creationKey, ChangeRequestOutcome outcome, int approverUserId, string bundleHash, DateTimeOffset decidedAtUtc)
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

        var decision = ChangeRequestDecision.Create(this, creationKey, outcome, approverUserId, decidedAtUtc);
        _decisions.Add(decision);
        Status = outcome == ChangeRequestOutcome.Approved ? ChangeRequestStatus.Approved : ChangeRequestStatus.Rejected;
        Touch();
        return decision;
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
