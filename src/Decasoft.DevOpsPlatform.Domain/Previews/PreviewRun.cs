using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Domain.Previews;

public static class PreviewErrorCodes
{
    public const string CreationKeyRequired = "previews.creation_key_required";
    public const string ReferenceInvalid = "previews.reference_invalid";
    public const string DeploymentInvalid = "previews.deployment_invalid";
    public const string VersionConflict = "previews.version_conflict";
    public const string NotAllowedInStatus = "previews.not_allowed_in_status";
    public const string RequestNotFound = "previews.request_not_found";
    public const string VersionNotFound = "previews.version_not_found";
    public const string NotAuthor = "previews.not_author";
    public const string BundleMismatch = "previews.bundle_mismatch";
    public const string RunNotFound = "previews.run_not_found";
    public const string EnvironmentMismatch = "previews.environment_mismatch";
    public const string CreationKeyInUse = "previews.creation_key_in_use";
    public const string TooManyOpen = "previews.too_many_open";

    /// <summary>The database refused a second run waiting or running for the same version.</summary>
    public const string OpenRunExists = "previews.open_run_exists";

    /// <summary>Why a request page offers its requester no preview: their roles don't allow one. The queue itself refuses with auth.forbidden.</summary>
    public const string RoleNotAllowed = "previews.role_not_allowed";
}

/// <summary>Why a run failed, as stored. Azure's own error code, when there is one, is kept apart in <see cref="PreviewRun.AzureErrorCode"/>.</summary>
public static class PreviewFailureCodes
{
    /// <summary>Azure refused the what-if; <see cref="PreviewRun.AzureErrorCode"/> says why, when Azure gave a code.</summary>
    public const string AzureError = "previews.azure_error";

    /// <summary>The preview identity could not sign in, or is not configured.</summary>
    public const string IdentityUnavailable = "previews.identity_unavailable";

    /// <summary>
    /// Written only by the worker running the call: its own call deadline fired, or the result arrived at or after
    /// <see cref="PreviewRun.ExpiresAtUtc"/>. A run no pass finished by its expiry is <see cref="PreviewRunStatus.NotFinished"/>.
    /// </summary>
    public const string TimedOut = "previews.timed_out";

    /// <summary>The deployment rebuilt for the call no longer hashes to the version's bundle hash.</summary>
    public const string BundleChanged = "previews.bundle_changed";

    public const string Error = "previews.error";
}

/// <summary>
/// Why a run is <see cref="PreviewRunStatus.NotFinished"/>, stored in <see cref="PreviewRun.FailureCode"/>: it expired before any
/// pass finished it, so nothing was checked and nothing failed (CLAUDE.md invariant 17).
/// </summary>
public static class PreviewNotFinishedReasons
{
    /// <summary>No pass took the run before its expiry.</summary>
    public const string NotStarted = "previews.not_started";

    /// <summary>A pass took the run and stopped (shutdown, crash, lost lease, a result not saved), and none finished it before its expiry.</summary>
    public const string Interrupted = "previews.interrupted";
}

public enum PreviewRunStatus
{
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    NotFinished = 5,
}

/// <summary>The what-if change types the platform stores (https://learn.microsoft.com/azure/azure-resource-manager/templates/deploy-what-if#change-types).</summary>
public enum PreviewChangeKind
{
    Create = 1,
    Delete = 2,
    Deploy = 3,
    Ignore = 4,
    Modify = 5,
    NoChange = 6,
    Unsupported = 7,
    Unknown = 8,
}

/// <param name="ResourceId">As Azure returned it: untrusted text.</param>
public sealed record PreviewChange(string ResourceId, PreviewChangeKind Kind);

/// <summary>
/// One what-if preview of a change request version, bound to that version's bundle hash. Written by the requester's queue
/// command and then only by the preview job, which acts for nobody, so it carries its own <see cref="Version"/> instead of
/// <see cref="AuditableEntity"/>'s stamps.
/// </summary>
public sealed partial class PreviewRun
{
    /// <summary>From queueing, and never extended by a pass taking the run again: a run still open by then is not finished, so one no pass can finish doesn't wait forever.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);

    // A call given less would mostly be cut off and stored as "took too long", though the wait or a restart used the time up.
    // A minute is a fifth of the default half-lease a call gets, and leaves 14 of the 15 minutes to take the run.
    public static readonly TimeSpan MinimumTimeToStart = TimeSpan.FromMinutes(1);

    public const int MaxStoredChanges = 500;

    // One job previews every queued run in turn, so one person's backlog delays everyone else's previews.
    public const int MaxOpenPerUser = 5;

    // Finishing expired rows rides on the job's claim; a bounded batch keeps that transaction short after a long outage.
    public const int ExpiredBatchSize = 20;
    public const int ResourceIdMaxLength = 2048;
    public const int DeploymentMaxLength = 65_536;
    public const int FailureCodeMaxLength = 64;
    public const int AzureErrorCodeMaxLength = 128;

    private readonly List<PreviewRunChange> _changes = [];

    private PreviewRun()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public int ChangeRequestId { get; private set; }

    public int VersionNumber { get; private set; }

    public string BundleHash { get; private set; } = string.Empty;

    public int RequestedByUserId { get; private set; }

    public PreviewRunStatus Status { get; private set; }

    public DateTimeOffset QueuedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    /// <summary>Set anew each time a pass takes the run, so a retried claim finds the run it already took.</summary>
    public Guid? ClaimKey { get; private set; }

    /// <summary>The deployment inputs and stack settings the job rebuilds the bundle from; values passed the secret scanner.</summary>
    public string Deployment { get; private set; } = string.Empty;

    public int CreateCount { get; private set; }

    public int DeleteCount { get; private set; }

    public int DeployCount { get; private set; }

    public int IgnoreCount { get; private set; }

    public int ModifyCount { get; private set; }

    public int NoChangeCount { get; private set; }

    public int UnsupportedCount { get; private set; }

    public int UnknownCount { get; private set; }

    public bool HasDelete { get; private set; }

    /// <summary>
    /// Changes counted but not stored: past <see cref="MaxStoredChanges"/>, or with an empty or overlong resource ID. Ignored
    /// resources are never stored and not counted here (<see cref="IgnoreCount"/>).
    /// </summary>
    public int ChangesOmitted { get; private set; }

    /// <summary>Why the run failed; for <see cref="PreviewRunStatus.NotFinished"/>, why it didn't finish (<see cref="PreviewNotFinishedReasons"/>).</summary>
    public string? FailureCode { get; private set; }

    /// <summary>Only a code Azure gave; never Azure's message text, which is untrusted and can echo template values.</summary>
    public string? AzureErrorCode { get; private set; }

    public int Version { get; private set; }

    public IReadOnlyCollection<PreviewRunChange> Changes => _changes;

    public static PreviewRun Queue(Guid creationKey, int changeRequestId, int versionNumber, string bundleHash, int requestedByUserId, string deployment, DateTimeOffset queuedAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(PreviewErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A preview needs a creation key.");
        }

        if (changeRequestId < 1 || versionNumber < 1 || requestedByUserId < 1 || !ChangeRequestVersion.IsBundleHash(bundleHash))
        {
            throw new DomainException(PreviewErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A preview needs a request, a version, its bundle hash and who asked for it.");
        }

        if (string.IsNullOrWhiteSpace(deployment) || deployment.Length > DeploymentMaxLength)
        {
            throw new DomainException(PreviewErrorCodes.DeploymentInvalid, DomainErrorKind.Validation, $"A preview's deployment is 1 to {DeploymentMaxLength} characters.");
        }

        var queuedAt = queuedAtUtc.ToUniversalTime();
        return new PreviewRun
        {
            CreationKey = creationKey,
            ChangeRequestId = changeRequestId,
            VersionNumber = versionNumber,
            BundleHash = bundleHash,
            RequestedByUserId = requestedByUserId,
            Status = PreviewRunStatus.Queued,
            QueuedAtUtc = queuedAt,
            ExpiresAtUtc = queuedAt + Timeout,
            Deployment = deployment,
        };
    }

    /// <summary>What a reader sees: a run still queued or running at its expiry has not finished, whatever its row says.</summary>
    public static PreviewRunStatus StatusAt(PreviewRunStatus stored, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        stored is PreviewRunStatus.Queued or PreviewRunStatus.Running && nowUtc >= expiresAtUtc ? PreviewRunStatus.NotFinished : stored;

    public static string NotFinishedReason(DateTimeOffset? startedAtUtc) =>
        startedAtUtc is null ? PreviewNotFinishedReasons.NotStarted : PreviewNotFinishedReasons.Interrupted;

    /// <returns><paramref name="code"/> when it reads as an Azure error code; null for anything else, such as message text.</returns>
    public static string? AzureErrorCodeOrNull(string? code) =>
        code is { Length: > 0 and <= AzureErrorCodeMaxLength } && AzureErrorCodePattern().IsMatch(code) ? code : null;

    /// <summary>
    /// Takes a queued run, or again a running one whose pass stopped, while at least <see cref="MinimumTimeToStart"/> is left: the
    /// job's lease is exclusive, so no other pass still runs it, and the new claim key and version make a late write of the
    /// stopped pass fail its version check.
    /// </summary>
    public void Start(int expectedVersion, Guid claimKey, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PreviewRunStatus.Queued, PreviewRunStatus.Running);
        if (claimKey == Guid.Empty)
        {
            throw new DomainException(PreviewErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "Taking a preview needs a claim key.");
        }

        if (ExpiresAtUtc - nowUtc < MinimumTimeToStart)
        {
            throw new DomainException(PreviewErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "The preview has too little time left before it expires to start.");
        }

        Status = PreviewRunStatus.Running;
        ClaimKey = claimKey;
        StartedAtUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// Records the counts of every change and stores up to <see cref="MaxStoredChanges"/> resource IDs, deletes first. An
    /// <see cref="PreviewChangeKind.Ignore"/> is counted only: incremental what-if names every other resource of the group so,
    /// and its ID would show a requester what the group holds beyond the request. A result that arrives at or after
    /// <see cref="ExpiresAtUtc"/> is recorded as timed out, so a run that reads as not finished never turns into a success.
    /// </summary>
    public void Succeed(int expectedVersion, IReadOnlyList<PreviewChange> changes, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(changes);
        RequireVersion(expectedVersion);
        RequireStatus(PreviewRunStatus.Running);
        if (nowUtc >= ExpiresAtUtc)
        {
            Finish(PreviewRunStatus.Failed, PreviewFailureCodes.TimedOut, azureErrorCode: null, nowUtc);
            return;
        }

        var kinds = changes.Select(change => change is null
            ? throw new ArgumentException("A change is missing.", nameof(changes))
            : Enum.IsDefined(change.Kind) ? change.Kind : PreviewChangeKind.Unknown).ToList();
        CreateCount = kinds.Count(kind => kind == PreviewChangeKind.Create);
        DeleteCount = kinds.Count(kind => kind == PreviewChangeKind.Delete);
        DeployCount = kinds.Count(kind => kind == PreviewChangeKind.Deploy);
        IgnoreCount = kinds.Count(kind => kind == PreviewChangeKind.Ignore);
        ModifyCount = kinds.Count(kind => kind == PreviewChangeKind.Modify);
        NoChangeCount = kinds.Count(kind => kind == PreviewChangeKind.NoChange);
        UnsupportedCount = kinds.Count(kind => kind == PreviewChangeKind.Unsupported);
        UnknownCount = kinds.Count(kind => kind == PreviewChangeKind.Unknown);
        HasDelete = DeleteCount > 0;

        var named = changes
            .Select((change, index) => (change.ResourceId, Kind: kinds[index]))
            .Where(change => change.Kind != PreviewChangeKind.Ignore)
            .ToList();
        var storable = named
            .Where(change => change.ResourceId is { Length: > 0 and <= ResourceIdMaxLength })
            .OrderBy(change => change.Kind == PreviewChangeKind.Delete ? 0 : 1)
            .Take(MaxStoredChanges)
            .ToList();
        _changes.AddRange(storable.Select(change => new PreviewRunChange(change.Kind, change.ResourceId)));
        ChangesOmitted = named.Count - storable.Count;
        Finish(PreviewRunStatus.Succeeded, failureCode: null, azureErrorCode: null, nowUtc);
    }

    public void Expire(int expectedVersion, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PreviewRunStatus.Queued, PreviewRunStatus.Running);
        if (nowUtc < ExpiresAtUtc)
        {
            throw new DomainException(PreviewErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "The preview hasn't expired.");
        }

        Finish(PreviewRunStatus.NotFinished, NotFinishedReason(StartedAtUtc), azureErrorCode: null, nowUtc);
    }

    /// <summary>Only the worker that ran the call fails a run, so a run no pass started never fails.</summary>
    /// <param name="failureCode">A platform code; anything else is stored as <see cref="PreviewFailureCodes.Error"/>.</param>
    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code (<see cref="AzureErrorCodeOrNull"/>).</param>
    public void Fail(int expectedVersion, string failureCode, string? azureErrorCode, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PreviewRunStatus.Running);
        var code = failureCode is { Length: > 0 and <= FailureCodeMaxLength } && FailureCodePattern().IsMatch(failureCode) ? failureCode : PreviewFailureCodes.Error;
        Finish(PreviewRunStatus.Failed, code, AzureErrorCodeOrNull(azureErrorCode), nowUtc);
    }

    private void Finish(PreviewRunStatus status, string? failureCode, string? azureErrorCode, DateTimeOffset nowUtc)
    {
        Status = status;
        FailureCode = failureCode;
        AzureErrorCode = azureErrorCode;
        FinishedAtUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    private void RequireVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(PreviewErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The preview changed after it was read.");
        }
    }

    private void RequireStatus(params ReadOnlySpan<PreviewRunStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException(PreviewErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, $"A preview that is {Status} can't do that.");
        }
    }

    // The same characters the database's check constraint allows: no space, so no sentence of message text fits.
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._:\-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex AzureErrorCodePattern();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FailureCodePattern();
}

/// <summary>A resource a succeeded preview named, with what would happen to it. Inserted once with the result; never changed.</summary>
public sealed class PreviewRunChange
{
    internal PreviewRunChange(PreviewChangeKind kind, string resourceId)
    {
        Kind = kind;
        ResourceId = resourceId;
    }

    private PreviewRunChange()
    {
    }

    public int Id { get; private set; }

    public int PreviewRunId { get; private set; }

    public PreviewChangeKind Kind { get; private set; }

    /// <summary>As Azure returned it: untrusted text, never parsed or shown as markup.</summary>
    public string ResourceId { get; private set; } = string.Empty;
}
