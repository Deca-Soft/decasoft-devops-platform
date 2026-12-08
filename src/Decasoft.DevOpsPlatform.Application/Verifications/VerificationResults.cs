using Decasoft.DevOpsPlatform.Application.Operations;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Verifications;

/// <param name="Stack">Null when the group has no stack of the version's name.</param>
public sealed record VerificationReading(IReadOnlyList<ComparedChange> Changes, StackReading? Stack);

/// <summary>
/// The job's writes of a verification's result, each in its own transaction and safe to repeat after a lost commit. A result
/// decides the request's status (Verified or Failed) only for the request's latest run, and is recorded for the person who started
/// the verification through <see cref="IJobActor"/>. Job-only: it takes no authorizer, and no page runs it.
/// </summary>
public sealed class VerificationResults(
    IRunVerificationRepository verifications,
    IChangeRequestRepository requests,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    IJobActor actor,
    IRequestEventPublisher events,
    TimeProvider time)
{
    /// <summary>Records what Azure answered; a verification already finished, by a lost commit or by its expiry, is left as it is.</summary>
    public Task<bool> RecordAsync(int runVerificationId, int expectedVersion, VerificationReading reading, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return FinishAsync(runVerificationId, verification => verification.Record(expectedVersion, reading.Changes, reading.Stack, time.GetUtcNow()), cancellationToken);
    }

    /// <param name="azureErrorCode">Kept only when it reads as an Azure error code.</param>
    public Task<bool> FailAsync(int runVerificationId, int expectedVersion, string failureCode, string? azureErrorCode, CancellationToken cancellationToken) =>
        FinishAsync(runVerificationId, verification => verification.Fail(expectedVersion, failureCode, azureErrorCode, time.GetUtcNow()), cancellationToken);

    // True only when this call finished the verification. A retry after a lost commit finds it finished and answers false too.
    private async Task<bool> FinishAsync(int runVerificationId, Action<RunVerification> finish, CancellationToken cancellationToken)
    {
        var changeRequestId = 0;
        var recorded = false;
        ChangedRequest? changed = null;
        await unitOfWork.ExecuteInTransactionAsync(
            async ct =>
            {
                changed = null;
                recorded = false;
                var verification = await verifications.GetForUpdateAsync(runVerificationId, ct).ConfigureAwait(false)
                    ?? throw new DomainException(VerificationErrorCodes.NotFound, DomainErrorKind.NotFound, "The verification doesn't exist.");
                changeRequestId = verification.ChangeRequestId;
                if (!RunVerification.Expiry.IsOpen(verification.Status))
                {
                    return;
                }

                finish(verification);
                recorded = true;
                changed = await SettleRequestAsync(verification, ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);

        events.PublishVerificationChanged(changeRequestId);
        if (changed is not null)
        {
            events.PublishRequestChanged(changeRequestId, changed.Version, changed.RequesterUserId);
        }

        return recorded;
    }

    private async Task<ChangedRequest?> SettleRequestAsync(RunVerification verification, CancellationToken cancellationToken)
    {
        var verified = verification.Status == VerificationStatus.Verified;
        if (!verified && verification.Status != VerificationStatus.Differences)
        {
            return null;
        }

        var request = await requests.GetForUpdateAsync(verification.ChangeRequestId, cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        // A result of an earlier run is kept but no longer decides the request: a later run, or a new version, has its own check.
        var latestRun = request.VersionCount == verification.VersionNumber && request.LatestVersionRuns == verification.Attempt;
        var settles = verified ? request.Status is ChangeRequestStatus.Run or ChangeRequestStatus.Failed : request.Status == ChangeRequestStatus.Run;
        if (!latestRun || !settles)
        {
            return null;
        }

        actor.ActAs(verification.RequestedByUserId);
        var now = time.GetUtcNow();
        if (verified)
        {
            request.MarkVerified(request.Version);
            audit.Add(AuditEntry.RequestVerified(Guid.NewGuid(), verification.RequestedByUserId, request, now));
        }
        else
        {
            request.MarkFailed(request.Version);
            audit.Add(AuditEntry.RequestFailed(Guid.NewGuid(), verification.RequestedByUserId, request, now));
        }

        return new ChangedRequest(request.Version, request.RequesterUserId);
    }
}
