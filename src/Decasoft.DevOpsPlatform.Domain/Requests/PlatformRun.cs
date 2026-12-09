using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Previews;

namespace Decasoft.DevOpsPlatform.Domain.Requests;

public enum PlatformRunStatus
{
    Queued = 1,

    /// <summary>A pass of the job took it: it sends the deployment, or follows one it sent.</summary>
    Running = 2,

    /// <summary>Azure's answer is recorded in <see cref="PlatformRun.Outcome"/>.</summary>
    Finished = 3,

    /// <summary>It expired open: <see cref="PlatformRunCodes.NotStarted"/> or <see cref="PlatformRunCodes.ResultUnknown"/>.</summary>
    NotFinished = 4,
}

/// <summary>
/// The platform's deployment of an approved version (DOP-170), queued by Run when an Admin who approved it pressed it, and carried
/// out by the preview job: it sends the deployment stack once, then reads the stack until Azure finishes it. Only the Run command
/// queues one, and only the job writes it afterwards, so it carries its own <see cref="Version"/>.
/// </summary>
public sealed class PlatformRun
{
    /// <summary>From queueing, and never extended: past it, a run nobody took never reached Azure, and one taken is left to its check.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromHours(2);

    /// <summary>How long the job waits between two reads of a deployment Azure is still running.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    public static readonly ExpiringRun<PlatformRunStatus> Expiry = new(
        PlatformRunStatus.Queued,
        PlatformRunStatus.Running,
        PlatformRunStatus.NotFinished,
        PlatformRunCodes.NotStarted,
        PlatformRunCodes.ResultUnknown,
        PlatformRunCodes.NotAllowedInStatus,
        "platform run");

    public const int OutcomeMaxLength = PreviewRun.FailureCodeMaxLength;

    private PlatformRun()
    {
    }

    public int Id { get; private set; }

    /// <summary>The Run command's key: the run's own, its stack's tag in Azure, and the start's audit entry's.</summary>
    public Guid CreationKey { get; private set; }

    public int ChangeRequestId { get; private set; }

    public int VersionNumber { get; private set; }

    public int Attempt { get; private set; }

    /// <summary>The approved bundle's hash: the deployment rebuilt to send must still hash to it.</summary>
    public string BundleHash { get; private set; } = string.Empty;

    /// <summary>The Admin who pressed Run: the job records the finish for them.</summary>
    public int RequestedByUserId { get; private set; }

    public PlatformRunStatus Status { get; private set; }

    public DateTimeOffset QueuedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? StartedAtUtc { get; private set; }

    /// <summary>When Azure accepted the stack's deployment; a later pass reads the stack instead of sending it again.</summary>
    public DateTimeOffset? DeploymentSentAtUtc { get; private set; }

    public DateTimeOffset? FinishedAtUtc { get; private set; }

    /// <summary>Set anew each time a pass takes the run, so a retried claim finds the one it already took.</summary>
    public Guid? ClaimKey { get; private set; }

    /// <summary>A <see cref="PlatformRunCodes"/> code once the run ended; null while it is open.</summary>
    public string? Outcome { get; private set; }

    /// <summary>Only a code Azure gave; never Azure's message text.</summary>
    public string? AzureErrorCode { get; private set; }

    public int Version { get; private set; }

    public static PlatformRun Queue(Guid creationKey, ChangeRequestRun run, DateTimeOffset queuedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (creationKey == Guid.Empty)
        {
            throw new DomainException(PlatformRunCodes.CreationKeyRequired, DomainErrorKind.Validation, "A platform run needs a creation key.");
        }

        if (run is not { Kind: ChangeRequestRunKind.Platform, MarkedByUserId: { } runBy })
        {
            throw new DomainException(PlatformRunCodes.ReferenceInvalid, DomainErrorKind.Validation, "A platform run is queued for an attempt the platform runs.");
        }

        var queuedAt = queuedAtUtc.ToUniversalTime();
        return new PlatformRun
        {
            CreationKey = creationKey,
            ChangeRequestId = run.ChangeRequestId,
            VersionNumber = run.VersionNumber,
            Attempt = run.Attempt,
            BundleHash = run.BundleHash,
            RequestedByUserId = runBy,
            Status = PlatformRunStatus.Queued,
            QueuedAtUtc = queuedAt,
            ExpiresAtUtc = queuedAt + Timeout,
        };
    }

    /// <summary>Whether a person reading it at <paramref name="nowUtc"/> sees it queued or deploying.</summary>
    public bool IsOpenAt(DateTimeOffset nowUtc) => Expiry.IsOpen(Expiry.StatusAt(Status, ExpiresAtUtc, nowUtc));

    /// <summary>
    /// Takes a queued run, or again a running one whose pass stopped (docs/17, the rule previews follow). Each pass only sends or
    /// reads the stack once, so any time left before the expiry is enough.
    /// </summary>
    public void Start(int expectedVersion, Guid claimKey, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PlatformRunStatus.Queued, PlatformRunStatus.Running);
        if (claimKey == Guid.Empty)
        {
            throw new DomainException(PlatformRunCodes.CreationKeyRequired, DomainErrorKind.Validation, "Taking a platform run needs a claim key.");
        }

        if (nowUtc >= ExpiresAtUtc)
        {
            throw new DomainException(PlatformRunCodes.NotAllowedInStatus, DomainErrorKind.Rule, "The platform run expired before a pass took it.");
        }

        Status = PlatformRunStatus.Running;
        ClaimKey = claimKey;
        StartedAtUtc ??= nowUtc.ToUniversalTime();
        Version++;
    }

    public void MarkSent(int expectedVersion, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PlatformRunStatus.Running);
        DeploymentSentAtUtc ??= nowUtc.ToUniversalTime();
        Version++;
    }

    /// <param name="outcome">
    /// How it ended: a <see cref="PlatformRunCodes"/> code of the run's end, never a refusal of Run itself. Once the deployment was
    /// sent, one that says nothing reached Azure is stored as <see cref="PlatformRunCodes.ResultUnknown"/>, for its check to settle.
    /// </param>
    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code.</param>
    public void Finish(int expectedVersion, string outcome, string? azureErrorCode, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PlatformRunStatus.Running);
        if (outcome is not (PlatformRunCodes.Succeeded or PlatformRunCodes.DeploymentFailed or PlatformRunCodes.AzureRefused
            or PlatformRunCodes.IdentityUnavailable or PlatformRunCodes.BundleChanged or PlatformRunCodes.ResultUnknown))
        {
            throw new DomainException(PlatformRunCodes.ReferenceInvalid, DomainErrorKind.Validation, "A platform run ends with one of its own outcomes.");
        }

        if (DeploymentSentAtUtc is not null && PlatformRunCodes.LeftAzureUnchanged(outcome))
        {
            End(PlatformRunStatus.Finished, PlatformRunCodes.ResultUnknown, azureErrorCode: null, nowUtc);
            return;
        }

        End(PlatformRunStatus.Finished, outcome, PreviewRun.AzureErrorCodeOrNull(azureErrorCode), nowUtc);
    }

    /// <summary>Open at its expiry: one no pass took never reached Azure; one a pass took may have, and its check settles it.</summary>
    public void Expire(int expectedVersion, DateTimeOffset nowUtc)
    {
        RequireVersion(expectedVersion);
        RequireStatus(PlatformRunStatus.Queued, PlatformRunStatus.Running);
        End(PlatformRunStatus.NotFinished, Expiry.ExpiredReason(StartedAtUtc, ExpiresAtUtc, nowUtc), azureErrorCode: null, nowUtc);
    }

    private void End(PlatformRunStatus status, string outcome, string? azureErrorCode, DateTimeOffset nowUtc)
    {
        Status = status;
        Outcome = outcome;
        AzureErrorCode = azureErrorCode;
        FinishedAtUtc = nowUtc.ToUniversalTime();
        Version++;
    }

    private void RequireVersion(int expectedVersion)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(PlatformRunCodes.VersionConflict, DomainErrorKind.Conflict, "The platform run changed after it was read.");
        }
    }

    private void RequireStatus(params ReadOnlySpan<PlatformRunStatus> allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new DomainException(PlatformRunCodes.NotAllowedInStatus, DomainErrorKind.Rule, $"A platform run that is {Status} can't do that.");
        }
    }
}
