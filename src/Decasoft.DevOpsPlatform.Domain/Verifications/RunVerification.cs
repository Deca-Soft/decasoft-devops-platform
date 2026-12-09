using System.Text.RegularExpressions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Domain.Verifications;

/// <summary>
/// One check, after a run was marked, that Azure holds what the approved version deploys: the deployment stack the scripts created
/// is read, and the version's deployment previewed again with full resource payloads. Queued by Mark as run or Verify again;
/// Verify again also finishes the request's expired open one as not finished; otherwise only the preview job writes it, finishing it
/// for the person who started it. Both can write it, so it carries its own <see cref="Version"/>.
/// </summary>
public sealed partial class RunVerification
{
    /// <summary>From queueing, and never extended by a pass taking the verification again (docs/17, the rule previews follow).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);

    public static readonly ExpiringRun<VerificationStatus> Expiry = new(
        VerificationStatus.Queued,
        VerificationStatus.Running,
        VerificationStatus.NotFinished,
        VerificationNotFinishedReasons.NotStarted,
        VerificationNotFinishedReasons.Interrupted,
        VerificationErrorCodes.NotAllowedInStatus,
        "verification");

    public const int MaxStoredChanges = 500;
    public const int MaxStoredStackResources = 500;

    // Finishing expired rows rides on the job's claim; a bounded batch keeps that transaction short after a long outage.
    public const int ExpiredBatchSize = 20;
    public const int ResourceIdMaxLength = PreviewRun.ResourceIdMaxLength;
    public const int PropertyPathMaxLength = 1024;
    public const int FailureCodeMaxLength = PreviewRun.FailureCodeMaxLength;
    public const int AzureCodeMaxLength = PreviewRun.AzureErrorCodeMaxLength;

    private readonly List<RunVerificationChange> _changes = [];
    private readonly List<RunVerificationStackResource> _stackResources = [];

    private RunVerification()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public int ChangeRequestId { get; private set; }

    public int VersionNumber { get; private set; }

    /// <summary>The run checked: the request's run with this version and attempt.</summary>
    public int Attempt { get; private set; }

    /// <summary>The approved version's bundle hash: the deployment rebuilt for the check must still hash to it.</summary>
    public string BundleHash { get; private set; } = string.Empty;

    /// <summary>Who marked the run or asked to verify it again: the job records the result for them.</summary>
    public int RequestedByUserId { get; private set; }

    public VerificationStatus Status { get; private set; }

    public DateTimeOffset QueuedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? StartedAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    /// <summary>Set anew each time a pass takes the verification, so a retried claim finds the one it already took.</summary>
    public Guid? ClaimKey { get; private set; }

    /// <summary>Resources of the template that differ from what the version deploys.</summary>
    public int DifferenceCount { get; private set; }

    /// <summary>Resources of the template Azure couldn't compare: Deploy, Unsupported or Unknown.</summary>
    public int NotComparableCount { get; private set; }

    public int NoDifferenceCount { get; private set; }

    /// <summary>
    /// Resources outside the request: incremental what-if names every other resource of the group as Ignore, so they are only
    /// counted, never stored, and a requester doesn't learn what the group holds.
    /// </summary>
    public int NotComparedCount { get; private set; }

    /// <summary>Change rows not stored: past <see cref="MaxStoredChanges"/>, or with an empty or overlong resource ID or path.</summary>
    public int ChangesOmitted { get; private set; }

    /// <summary>Whether the stack the scripts create was found; null until the verification recorded a result.</summary>
    public bool? StackFound { get; private set; }

    /// <summary>Azure's provisioning state of the stack, kept only when it reads as a code.</summary>
    public string? StackProvisioningState { get; private set; }

    public int AppliedCount { get; private set; }

    public int FailedCount { get; private set; }

    public int StackResourcesOmitted { get; private set; }

    /// <summary>Whether the deployment's template hash was compared with the approved bundle's (<see cref="TemplateHashChecks"/>).</summary>
    public string? TemplateHashCheck { get; private set; }

    /// <summary>Why the verification could not verify; for <see cref="VerificationStatus.NotFinished"/>, why it didn't finish.</summary>
    public string? FailureCode { get; private set; }

    /// <summary>Only a code Azure gave; never Azure's message text.</summary>
    public string? AzureErrorCode { get; private set; }

    public int Version { get; private set; }

    public IReadOnlyCollection<RunVerificationChange> Changes => _changes;

    public IReadOnlyCollection<RunVerificationStackResource> StackResources => _stackResources;

    public static RunVerification Queue(Guid creationKey, int changeRequestId, int versionNumber, int attempt, string bundleHash, int requestedByUserId, DateTimeOffset queuedAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(VerificationErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A verification needs a creation key.");
        }

        if (changeRequestId < 1 || versionNumber < 1 || attempt < 1 || requestedByUserId < 1 || !ChangeRequestVersion.IsBundleHash(bundleHash))
        {
            throw new DomainException(
                VerificationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A verification needs a request's run, its version's bundle hash and who asked for it.");
        }

        var queuedAt = queuedAtUtc.ToUniversalTime();
        return new RunVerification
        {
            CreationKey = creationKey,
            ChangeRequestId = changeRequestId,
            VersionNumber = versionNumber,
            Attempt = attempt,
            BundleHash = bundleHash,
            RequestedByUserId = requestedByUserId,
            Status = VerificationStatus.Queued,
            QueuedAtUtc = queuedAt,
            ExpiresAtUtc = queuedAt + Timeout,
        };
    }

    /// <summary>Whether a person reading it at <paramref name="nowUtc"/> sees it waiting or running.</summary>
    public bool IsOpenAt(DateTimeOffset nowUtc) => Expiry.IsOpen(Expiry.StatusAt(Status, ExpiresAtUtc, nowUtc));

    /// <summary>Takes a queued verification, or again a running one whose pass stopped, as a preview run is taken (docs/17).</summary>
    public void Start(int expectedVersion, Guid claimKey, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(VerificationStatus.Queued, VerificationStatus.Running);
        if (claimKey == Guid.Empty)
        {
            throw new DomainException(VerificationErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "Taking a verification needs a claim key.");
        }

        Expiry.RequireTimeToStart(ExpiresAtUtc, nowUtc);
        Status = VerificationStatus.Running;
        ClaimKey = claimKey;
        StartedAtUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>
    /// Records what Azure answered (docs/05, first rule layer): NoChange, and a Modify whose every property change is NoEffect, are
    /// no difference; Create, Delete and any other Modify are; Deploy, Unsupported and Unknown can't be compared, so the
    /// verification could not verify; Ignore is a count only. The stack decides first: missing, still deploying, or ended failed,
    /// canceled or with failed resources, the verification could not verify, and so it does when no template resource was compared.
    /// A result that arrives at or after <see cref="ExpiresAtUtc"/> is recorded as timed out, so a verification that reads as not
    /// finished never turns into a result.
    /// </summary>
    /// <param name="stack">The stack as read; null when Azure has no stack of that name.</param>
    public void Record(int expectedVersion, IReadOnlyList<ComparedChange> changes, StackReading? stack, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(changes);
        RequireVersion(expectedVersion);
        RequireStatus(VerificationStatus.Running);
        if (nowUtc >= ExpiresAtUtc)
        {
            Finish(VerificationStatus.CouldNotVerify, VerificationFailureCodes.TimedOut, azureErrorCode: null, nowUtc);
            return;
        }

        List<(string ResourceId, PreviewChangeKind Kind, ComparedProperty? Property)> rows = [];
        foreach (var change in changes)
        {
            ArgumentNullException.ThrowIfNull(change, nameof(changes));
            var kind = Enum.IsDefined(change.Kind) ? change.Kind : PreviewChangeKind.Unknown;
            var differing = (change.Properties ?? []).Where(p => p is not null && p.Kind != PropertyChangeKind.NoEffect).ToList();
            switch (kind)
            {
                case PreviewChangeKind.Ignore:
                    NotComparedCount++;
                    break;
                case PreviewChangeKind.NoChange:
                case PreviewChangeKind.Modify when change.Properties is { Count: > 0 } && differing.Count == 0:
                    NoDifferenceCount++;
                    break;
                case PreviewChangeKind.Create or PreviewChangeKind.Delete or PreviewChangeKind.Modify:
                    DifferenceCount++;
                    rows.AddRange(differing.Count == 0 ? [(change.ResourceId, kind, null)] : differing.Select(p => (change.ResourceId, kind, (ComparedProperty?)p)));
                    break;
                default:
                    NotComparableCount++;
                    rows.Add((change.ResourceId, kind, null));
                    break;
            }
        }

        var storable = rows
            .Where(row => row.ResourceId is { Length: > 0 and <= ResourceIdMaxLength } && row.Property?.Path is null or { Length: > 0 and <= PropertyPathMaxLength })
            .OrderBy(row => row.Kind == PreviewChangeKind.Delete ? 0 : 1)
            .Take(MaxStoredChanges)
            .ToList();
        _changes.AddRange(storable.Select(row => new RunVerificationChange(row.ResourceId, row.Kind, row.Property?.Path, row.Property?.Kind)));
        ChangesOmitted = rows.Count - storable.Count;
        RecordStack(stack);
        TemplateHashCheck = TemplateHashChecks.NotChecked;

        var couldNotVerify = StackProblem(stack)
            ?? (NotComparableCount > 0 ? VerificationFailureCodes.NotComparable : null)
            ?? (DifferenceCount + NoDifferenceCount == 0 ? VerificationFailureCodes.NothingCompared : null);
        if (couldNotVerify is not null)
        {
            Finish(VerificationStatus.CouldNotVerify, couldNotVerify, azureErrorCode: null, nowUtc);
        }
        else
        {
            Finish(DifferenceCount > 0 ? VerificationStatus.Differences : VerificationStatus.Verified, failureCode: null, azureErrorCode: null, nowUtc);
        }
    }

    // Azure's terminal stack states (DeploymentStackProvisioningState); every other state is still on its way to one of them.
    private string? StackProblem(StackReading? stack) => stack?.ProvisioningState switch
    {
        _ when stack is null => VerificationFailureCodes.DeploymentNotFound,
        { } state when state.Equals("Succeeded", StringComparison.OrdinalIgnoreCase) =>
            FailedCount > 0 ? VerificationFailureCodes.DeploymentFailed : null,
        { } state when state.Equals("Failed", StringComparison.OrdinalIgnoreCase) || state.Equals("Canceled", StringComparison.OrdinalIgnoreCase) =>
            VerificationFailureCodes.DeploymentFailed,
        _ => VerificationFailureCodes.DeploymentInProgress,
    };

    public void Expire(int expectedVersion, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(VerificationStatus.Queued, VerificationStatus.Running);
        Finish(VerificationStatus.NotFinished, Expiry.ExpiredReason(StartedAtUtc, ExpiresAtUtc, nowUtc), azureErrorCode: null, nowUtc);
    }

    /// <summary>The check queued after a platform run takes the place of this one, which was open when the run ended (DOP-170).</summary>
    public void Supersede(int expectedVersion, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(VerificationStatus.Queued, VerificationStatus.Running);
        Finish(VerificationStatus.NotFinished, VerificationNotFinishedReasons.Superseded, azureErrorCode: null, nowUtc);
    }

    /// <summary>Only the worker that ran the check records that it could not verify, so a verification no pass started never does.</summary>
    /// <param name="failureCode">A platform code; anything else is stored as <see cref="VerificationFailureCodes.Error"/>.</param>
    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code.</param>
    public void Fail(int expectedVersion, string failureCode, string? azureErrorCode, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(VerificationStatus.Running);
        var code = failureCode is { Length: > 0 and <= FailureCodeMaxLength } && FailureCodePattern().IsMatch(failureCode) ? failureCode : VerificationFailureCodes.Error;
        Finish(VerificationStatus.CouldNotVerify, code, PreviewRun.AzureErrorCodeOrNull(azureErrorCode), nowUtc);
    }

    private void RecordStack(StackReading? stack)
    {
        StackFound = stack is not null;
        if (stack is null)
        {
            return;
        }

        StackProvisioningState = PreviewRun.AzureErrorCodeOrNull(stack.ProvisioningState);
        var resources = stack.Resources.Where(resource => resource is not null && Enum.IsDefined(resource.State)).ToList();
        AppliedCount = resources.Count(resource => resource.State == StackResourceState.Applied);
        FailedCount = resources.Count(resource => resource.State == StackResourceState.Failed);
        var storable = resources
            .Where(resource => resource.ResourceId is { Length: > 0 and <= ResourceIdMaxLength })
            .OrderBy(resource => resource.State == StackResourceState.Failed ? 0 : 1)
            .Take(MaxStoredStackResources)
            .ToList();
        _stackResources.AddRange(storable.Select(resource =>
            new RunVerificationStackResource(resource.ResourceId, resource.State, PreviewRun.AzureErrorCodeOrNull(resource.ErrorCode))));
        StackResourcesOmitted = stack.Resources.Count - storable.Count;
    }

    private void Finish(VerificationStatus status, string? failureCode, string? azureErrorCode, DateTimeOffset nowUtc)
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
            throw new DomainException(VerificationErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The verification changed after it was read.");
        }
    }

    private void RequireStatus(params ReadOnlySpan<VerificationStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException(VerificationErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, $"A verification that is {Status} can't do that.");
        }
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9._]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FailureCodePattern();
}

/// <summary>
/// A resource of the template that differs or couldn't be compared, with one property path and its change type for a Modify; never
/// a property's value. Inserted once with the result; never changed.
/// </summary>
public sealed class RunVerificationChange
{
    internal RunVerificationChange(string resourceId, PreviewChangeKind kind, string? propertyPath, PropertyChangeKind? propertyChange)
    {
        ResourceId = resourceId;
        Kind = kind;
        PropertyPath = propertyPath;
        PropertyChange = propertyChange;
    }

    private RunVerificationChange()
    {
    }

    public int Id { get; private set; }

    public int RunVerificationId { get; private set; }

    /// <summary>As Azure returned it: untrusted text, never parsed or shown as markup.</summary>
    public string ResourceId { get; private set; } = string.Empty;

    public PreviewChangeKind Kind { get; private set; }

    /// <summary>As Azure returned it: untrusted text.</summary>
    public string? PropertyPath { get; private set; }

    public PropertyChangeKind? PropertyChange { get; private set; }
}

/// <summary>A resource the deployment stack applied or failed to apply. Inserted once with the result; never changed.</summary>
public sealed class RunVerificationStackResource
{
    internal RunVerificationStackResource(string resourceId, StackResourceState state, string? errorCode)
    {
        ResourceId = resourceId;
        State = state;
        ErrorCode = errorCode;
    }

    private RunVerificationStackResource()
    {
    }

    public int Id { get; private set; }

    public int RunVerificationId { get; private set; }

    /// <summary>As Azure returned it: untrusted text.</summary>
    public string ResourceId { get; private set; } = string.Empty;

    public StackResourceState State { get; private set; }

    /// <summary>Only a code Azure gave for a failed resource; never its message.</summary>
    public string? ErrorCode { get; private set; }
}
