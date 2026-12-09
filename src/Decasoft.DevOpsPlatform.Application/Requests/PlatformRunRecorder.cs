using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The start of a platform run (DOP-170), for a runner <see cref="ChangeRequestPlatformRuns"/> already demanded: one transaction that
/// reads the switch, the request and its approvals again, puts the request in Run, writes the audit entry and queues the run. It
/// calls no Azure; the job deploys once this committed.
/// </summary>
public sealed class PlatformRunRecorder(
    IUnitOfWork unitOfWork,
    IAuditEntryRepository audit,
    IChangeRequestRepository requests,
    PlatformRunChecks checks,
    PlatformRunQueuing queue,
    IRequestEventPublisher events,
    TimeProvider time)
{
    /// <summary>Whether this same command already queued its run: a repeat answers as queued before any other check.</summary>
    /// <exception cref="DomainException"><see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> when another command used the key.</exception>
    public Task<bool> QueuedBeforeAsync(RunRequestCommand command, int runnerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandKeys.RanBeforeAsync(audit, command.CommandKey, AuditEntry.ChangeRequestRunStarted, command.ChangeRequestId, runnerUserId, cancellationToken);
    }

    /// <exception cref="DomainException">
    /// <see cref="PlatformRunCodes.ExecutionOff"/>; as <see cref="PlatformRunChecks.RequireRunnableAsync"/> and
    /// <see cref="PlatformRunChecks.RequireApprovalsAsync"/>, read again inside the transaction; <see cref="PlatformRunCodes.CheckStillOpen"/>.
    /// </exception>
    public async Task StartAsync(RunRequestCommand command, int runnerUserId, RequestScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var outcome = await KeyedRequestCommand.RunStepAsync(
            unitOfWork,
            audit,
            new StepKey(command.CommandKey, AuditEntry.ChangeRequestRunStarted, command.ChangeRequestId, runnerUserId),
            async (_, ct) => new KeyedOutcome(await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.Changed, ct).ConfigureAwait(false), []),
            async ct =>
            {
                // Turned off while the checks ran: nothing is queued (docs/10 "When a change applies").
                await checks.RequireExecutionOnAsync(ct).ConfigureAwait(false);
                var facts = await checks.RequireRunnableAsync(command, runnerUserId, scope, ct).ConfigureAwait(false);
                var isProduction = await checks.RequireApprovalsAsync(facts, ct).ConfigureAwait(false);
                await queue.RequireNoOpenCheckAsync(command.ChangeRequestId, ct).ConfigureAwait(false);
                var request = await requests.GetForUpdateWithRunsAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                // The approvals were counted on the request as this read saw it; one changed since is refused, never recounted.
                if (facts.Version != request.Version)
                {
                    throw VersionConflict();
                }

                var now = time.GetUtcNow();
                var run = request.StartPlatformRun(command.ExpectedVersion, command.CommandKey, runnerUserId, facts.Approvers.Distinct().Count(), isProduction, now);
                audit.Add(AuditEntry.RequestRunStarted(command.CommandKey, runnerUserId, request, now));
                queue.Add(command.CommandKey, run);
                return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
            },
            VersionConflict,
            cancellationToken).ConfigureAwait(false);
        queue.Wake();
        if (outcome.Changed is { } changed)
        {
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }
    }

    public Task<PlatformRunDto?> ReadLatestRunAsync(int changeRequestId, CancellationToken cancellationToken) => queue.ReadLatestAsync(changeRequestId, cancellationToken);

    private static DomainException VersionConflict() =>
        new(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
}
