using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <param name="Scope">The request scope of the roles the guard returned for the command.</param>
/// <param name="MarksAnyRequest">Those roles read any request's previews, so they mark a request someone else made.</param>
public sealed record RunMarker(int UserId, RequestScope Scope, bool MarksAnyRequest);

/// <summary>The transaction of <see cref="ChangeRequestRuns.MarkRunAsync"/>, for a marker that service has already demanded.</summary>
public sealed class RequestRunRecorder(
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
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
                if (facts.RequesterUserId != marker.UserId && !marker.MarksAnyRequest)
                {
                    throw new DomainException(AuthErrorCodes.Forbidden, DomainErrorKind.Forbidden, "Only the requester and the approvers mark a request as run.");
                }

                var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                // The approvals were counted on the request as the first read saw it; one changed since is refused, never recounted.
                if (facts.Version != request.Version)
                {
                    throw VersionConflict();
                }

                var environment = await environments.GetAsync(request.EnvironmentId, e => new EnvironmentRule(e.IsProduction), ct).ConfigureAwait(false)
                    ?? throw ChangeRequest.EnvironmentNotFoundError();
                request.MarkRun(command.ExpectedVersion, command.CommandKey, marker.UserId, facts.Approvals, environment.IsProduction, time.GetUtcNow());
                audit.Add(AuditEntry.RequestMarkedRun(command.CommandKey, marker.UserId, request, time.GetUtcNow()));
                return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
            },
            VersionConflict,
            cancellationToken).ConfigureAwait(false);
        if (outcome.Changed is { } changed)
        {
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }
    }

    private static DomainException VersionConflict() =>
        new(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");

    private sealed record RunFacts(int RequesterUserId, int Version, int Approvals);

    private sealed record EnvironmentRule(bool IsProduction);
}
