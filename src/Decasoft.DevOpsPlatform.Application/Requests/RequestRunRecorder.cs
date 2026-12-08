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
        var attempts = 0;
        ChangedRequest? changed = null;
        try
        {
            await unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    attempts++;
                    changed = null;
                    if (await CommandKeys.EntryOfAsync(audit, command.CommandKey, AuditEntry.ChangeRequestMarkedRun, command.ChangeRequestId, marker.UserId, ct).ConfigureAwait(false) is not null)
                    {
                        // Only a re-run within this call publishes again. A separate repeat publishes nothing: its first call did, unless
                        // that call's retries gave up after the commit, and then open pages catch up only on their next read.
                        if (attempts > 1)
                        {
                            changed = await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, ChangeRequestProjections.Changed, ct).ConfigureAwait(false);
                        }

                        return;
                    }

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
                        throw new DomainException(ChangeRequestErrorCodes.VersionConflict, DomainErrorKind.Conflict, "The change request changed after it was read.");
                    }

                    var environment = await environments.GetAsync(request.EnvironmentId, e => new EnvironmentRule(e.IsProduction), ct).ConfigureAwait(false)
                        ?? throw ChangeRequest.EnvironmentNotFoundError();
                    request.MarkRun(command.ExpectedVersion, command.CommandKey, marker.UserId, facts.Approvals, environment.IsProduction, time.GetUtcNow());
                    audit.Add(AuditEntry.RequestMarkedRun(command.CommandKey, marker.UserId, request, time.GetUtcNow()));
                    changed = new ChangedRequest(request.Version, request.RequesterUserId);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code is PersistenceErrorCodes.DuplicateKey or PersistenceErrorCodes.ConcurrencyConflict)
        {
            // Only a run with this command's key is done: another session's run of the same version meanwhile is a conflict.
            if (!await CommandKeys.RanBeforeAsync(audit, command.CommandKey, AuditEntry.ChangeRequestMarkedRun, command.ChangeRequestId, marker.UserId, cancellationToken).ConfigureAwait(false))
            {
                throw;
            }
        }

        if (changed is not null)
        {
            events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
        }
    }

    private sealed record RunFacts(int RequesterUserId, int Version, int Approvals);

    private sealed record EnvironmentRule(bool IsProduction);
}
