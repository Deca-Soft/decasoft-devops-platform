using System.Security.Cryptography;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The two transactions of a platform run (DOP-170), for a runner <see cref="ChangeRequestPlatformRuns"/> already demanded: the
/// start, whose audit entry is saved before Azure is called, and the finish, which records the deployment's answer and queues the
/// verification after the run (DOP-191). Neither calls Azure.
/// </summary>
public sealed class PlatformRunRecorder(
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    VerificationQueuing verifications,
    IRequestEventPublisher events,
    TimeProvider time)
{
    /// <summary>Puts the request in Run with a platform run and writes the audit entry of the start, in one transaction.</summary>
    /// <returns>
    /// Whether this call started the run, so it deploys: false when an earlier call with the same key already started it, and that
    /// call deploys.
    /// </returns>
    /// <exception cref="DomainException">As <see cref="PlatformRunChecks.RequireRunnableAsync"/>, read again inside the transaction; <see cref="ChangeRequestErrorCodes.ApprovalsMissing"/>.</exception>
    public async Task<bool> StartAsync(RunRequestCommand command, int runnerUserId, RequestScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var started = false;
        var outcome = await KeyedRequestCommand.RunStepAsync(
            unitOfWork,
            audit,
            new StepKey(command.CommandKey, AuditEntry.ChangeRequestRunStarted, command.ChangeRequestId, runnerUserId),
            async (_, ct) =>
            {
                // Only a re-run of this call gets here: its first attempt committed the start, and nothing deployed yet.
                started = true;
                return new KeyedOutcome(await requests.GetVisibleAsync(command.ChangeRequestId, scope, ChangeRequestProjections.Changed, ct).ConfigureAwait(false), []);
            },
            async ct =>
            {
                started = false;
                var facts = await RequireRunnableAsync(command, runnerUserId, scope, ct).ConfigureAwait(false);
                var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                // The approvals were counted on the request as the first read saw it; one changed since is refused, never recounted.
                if (facts.Version != request.Version)
                {
                    throw VersionConflict();
                }

                var environment = await environments.GetAsync(request.EnvironmentId, e => new EnvironmentRule(e.IsProduction), ct).ConfigureAwait(false)
                    ?? throw ChangeRequest.EnvironmentNotFoundError();
                var now = time.GetUtcNow();
                request.StartPlatformRun(command.ExpectedVersion, command.CommandKey, runnerUserId, facts.Approvers.Distinct().Count(), environment.IsProduction, now);
                audit.Add(AuditEntry.RequestRunStarted(command.CommandKey, runnerUserId, request, now));
                started = true;
                return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
            },
            VersionConflict,
            cancellationToken).ConfigureAwait(false);
        if (outcome.Changed is { } changed)
        {
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }

        return started;
    }

    /// <summary>
    /// Records what the deployment answered and queues the verification of the run, unless one already waits or the request left
    /// Run meanwhile. Keyed by a key derived from the command's, so a repeat records it once.
    /// </summary>
    /// <param name="outcomeCode"><see cref="PlatformRunCodes.Succeeded"/>, or the deployment's failure code.</param>
    public async Task FinishAsync(RunRequestCommand command, int runnerUserId, string outcomeCode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var finishKey = FinishKeyOf(command.CommandKey);
        var queued = false;
        try
        {
            await KeyedRequestCommand.RunStepAsync(
                unitOfWork,
                audit,
                new StepKey(finishKey, AuditEntry.ChangeRequestRunFinished, command.ChangeRequestId, runnerUserId),
                (_, _) => Task.FromResult(KeyedOutcome.Nothing),
                async ct =>
                {
                    queued = false;
                    var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    audit.Add(AuditEntry.RequestRunFinished(finishKey, runnerUserId, request, outcomeCode, time.GetUtcNow()));
                    if (request.Status == ChangeRequestStatus.Run && await verifications.GetOpenAsync(request.Id, ct).ConfigureAwait(false) is null)
                    {
                        verifications.Add(finishKey, request, runnerUserId);
                        queued = true;
                    }

                    return KeyedOutcome.Nothing;
                },
                otherwise: null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == VerificationErrorCodes.OpenExists)
        {
            // Verify again queued one between the read and the insert; that one checks the run.
            queued = false;
        }

        if (queued)
        {
            verifications.Wake();
            events.PublishVerificationChanged(command.ChangeRequestId);
        }
    }

    /// <summary>The finish's own key: the start's entry holds the command's key, and the ledger keeps one entry per key.</summary>
    internal static Guid FinishKeyOf(Guid commandKey)
    {
        Span<byte> input = stackalloc byte[17];
        commandKey.TryWriteBytes(input);
        input[16] = 0x46;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private async Task<RunFacts> RequireRunnableAsync(RunRequestCommand command, int runnerUserId, RequestScope scope, CancellationToken cancellationToken)
    {
        var facts = await requests.GetVisibleAsync(command.ChangeRequestId, scope, PlatformRunChecks.FactsOf, cancellationToken).ConfigureAwait(false)
            ?? throw ChangeRequest.NotFoundError();
        if (!facts.Approvers.Contains(runnerUserId))
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAnApprover, DomainErrorKind.Forbidden, "Only an approver of this version runs it.");
        }

        if (!string.Equals(facts.LatestBundleHash, command.BundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.BundleChanged, DomainErrorKind.Conflict, "The request has a newer version than the one shown.");
        }

        return facts;
    }

    private static DomainException VersionConflict() =>
        new(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");

    private sealed record EnvironmentRule(bool IsProduction);
}
