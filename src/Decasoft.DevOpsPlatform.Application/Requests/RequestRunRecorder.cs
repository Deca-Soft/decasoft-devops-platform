using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Verifications;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Verifications;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Scope">The request scope of the roles the guard returned for the command.</param>
/// <param name="MarksAnyRequest">Those roles read any request's previews, so they mark a request someone else made.</param>
public sealed record RunMarker(int UserId, RequestScope Scope, bool MarksAnyRequest);

/// <summary>
/// The transactions of <see cref="ChangeRequestRuns.MarkRunAsync"/> and <see cref="ChangeRequestRuns.VerifyAgainAsync"/>, for a
/// marker that service has already demanded. Each queues a verification of the latest run; neither calls Azure.
/// </summary>
public sealed class RequestRunRecorder(
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    VerificationQueuing verifications,
    IRequestEventPublisher events,
    TimeProvider time)
{
    // Property access and constructors only: the repository translates it to SQL.
    private static readonly Expression<Func<ChangeRequest, RunFacts>> RunFactsOf = r => new RunFacts(
        r.RequesterUserId,
        r.Version,
        r.Decisions.Where(d => d.VersionNumber == r.VersionCount && d.Outcome == ChangeRequestOutcome.Approved).Select(d => d.ApproverUserId).Distinct().Count());

    public async Task MarkRunAsync(ChangeRequestStepCommand command, RunMarker marker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(marker);
        // Only a run with this command's key is done: another person's run of the same version meanwhile is a conflict.
        var outcome = await KeyedRequestCommand.RunStepAsync(
            unitOfWork,
            audit,
            new StepKey(command.CommandKey, AuditEntry.ChangeRequestMarkedRun, command.ChangeRequestId, marker.UserId),
            async (_, ct) => new KeyedOutcome(await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, ChangeRequestProjections.Changed, ct).ConfigureAwait(false), []),
            async ct =>
            {
                var facts = await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, RunFactsOf, ct).ConfigureAwait(false)
                    ?? throw ChangeRequest.NotFoundError();
                RequireMarker(facts.RequesterUserId, marker);
                var request = await requests.GetForUpdateWithRunsAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                // The approvals were counted on the request as the first read saw it; one changed since is refused, never recounted.
                if (facts.Version != request.Version)
                {
                    throw VersionConflict();
                }

                var environment = await environments.GetAsync(request.EnvironmentId, e => new EnvironmentRule(e.IsProduction), ct).ConfigureAwait(false)
                    ?? throw ChangeRequest.EnvironmentNotFoundError();
                // A check of an earlier attempt or version, started by Verify again before a Retry or a fix, holds the request's one open slot.
                if (request.Status == ChangeRequestStatus.Approved && await verifications.GetOpenAsync(request.Id, ct).ConfigureAwait(false) is not null)
                {
                    throw new DomainException(
                        VerificationErrorCodes.OpenExists, DomainErrorKind.Conflict, "A check of an earlier run is still waiting or running; mark the request as run once it finishes.");
                }

                request.MarkRun(command.ExpectedVersion, command.CommandKey, marker.UserId, facts.Approvals, environment.IsProduction, time.GetUtcNow());
                audit.Add(AuditEntry.RequestMarkedRun(command.CommandKey, marker.UserId, request, time.GetUtcNow()));
                verifications.Add(command.CommandKey, request, marker.UserId);
                return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
            },
            VersionConflict,
            cancellationToken).ConfigureAwait(false);
        if (outcome.Changed is { } changed)
        {
            verifications.Wake();
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }
    }

    /// <summary>
    /// Queues a new verification of the latest run of a request in Run or Failed. It changes no status: only the recorded result
    /// does. While one waits or runs, the command queues nothing and the page keeps showing that one.
    /// </summary>
    /// <returns>Whether a check was queued: false when one was already waiting or running.</returns>
    public async Task<bool> VerifyAgainAsync(ChangeRequestStepCommand command, RunMarker marker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(marker);
        var queued = false;
        try
        {
            await KeyedRequestCommand.RunStepAsync(
                unitOfWork,
                audit,
                new StepKey(command.CommandKey, AuditEntry.ChangeRequestVerificationQueued, command.ChangeRequestId, marker.UserId),
                (_, _) =>
                {
                    queued = true;
                    return Task.FromResult(KeyedOutcome.Nothing);
                },
                async ct =>
                {
                    queued = false;
                    var facts = await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, r => new RequesterFact(r.RequesterUserId), ct).ConfigureAwait(false)
                        ?? throw ChangeRequest.NotFoundError();
                    RequireMarker(facts.RequesterUserId, marker);
                    var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    if (request.Version != command.ExpectedVersion)
                    {
                        throw VersionConflict();
                    }

                    if (request.Status is not (ChangeRequestStatus.Run or ChangeRequestStatus.Failed))
                    {
                        throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only a run or failed request is verified again.");
                    }

                    await verifications.RequireNoPlatformRunAsync(request.Id, ct).ConfigureAwait(false);
                    if (await verifications.GetOpenAsync(request.Id, ct).ConfigureAwait(false) is not null)
                    {
                        return KeyedOutcome.Nothing;
                    }

                    verifications.Add(command.CommandKey, request, marker.UserId);
                    audit.Add(AuditEntry.RequestVerificationQueued(command.CommandKey, marker.UserId, request, time.GetUtcNow()));
                    queued = true;
                    return KeyedOutcome.Nothing;
                },
                otherwise: null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == VerificationErrorCodes.OpenExists)
        {
            // Another press queued one between the read and the insert; the page shows that one.
            return false;
        }

        if (queued)
        {
            verifications.Wake();
            events.PublishVerificationChanged(command.ChangeRequestId);
        }

        return queued;
    }

    internal static void RequireMarker(int requesterUserId, RunMarker marker)
    {
        if (requesterUserId != marker.UserId && !marker.MarksAnyRequest)
        {
            throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers mark a request as run or verify it.");
        }
    }

    internal static DomainException VersionConflict() =>
        new(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");

    private sealed record RequesterFact(int RequesterUserId);

    private sealed record RunFacts(int RequesterUserId, int Version, int Approvals);

    private sealed record EnvironmentRule(bool IsProduction);
}
