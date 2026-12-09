using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Projects;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Application.Requests;

/// <summary>
/// The transaction of <see cref="ChangeRequestRuns.RetryAsync"/>, for a marker that service has already demanded: a failed request
/// is approved again on the same version, with a new attempt not run yet, only while running that version again is still what
/// was approved, for the place it was approved for, and undoes no newer run of the stack. Never calls Azure.
/// </summary>
public sealed class RequestRetries(
    IChangeRequestRepository requests,
    IProjectEnvironmentRepository environments,
    IAuditEntryRepository audit,
    IUnitOfWork unitOfWork,
    ApprovedScripts scripts,
    IRequestEventPublisher events,
    TimeProvider time)
{
    // Property access and constructors only: the repository translates it to SQL.
    private static readonly Expression<Func<ChangeRequest, RetryFacts>> RetryFactsOf = r => new RetryFacts(
        r.RequesterUserId,
        r.Version,
        r.Decisions.Where(d => d.VersionNumber == r.VersionCount && d.Outcome == ChangeRequestOutcome.Approved).Select(d => d.ApproverUserId).Distinct().Count(),
        r.Runs.Max(run => run.MarkedAtUtc));

    public async Task RetryAsync(ChangeRequestStepCommand command, RunMarker marker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(marker);
        (int EnvironmentId, string StackKey)? stack = null;
        try
        {
            var outcome = await KeyedRequestCommand.RunStepAsync(
                unitOfWork,
                audit,
                new StepKey(command.CommandKey, AuditEntry.ChangeRequestRetried, command.ChangeRequestId, marker.UserId),
                async (_, ct) => new KeyedOutcome(await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, ChangeRequestProjections.Changed, ct).ConfigureAwait(false), []),
                async ct =>
                {
                    stack = null;
                    var facts = await requests.GetVisibleAsync(command.ChangeRequestId, marker.Scope, RetryFactsOf, ct).ConfigureAwait(false)
                        ?? throw ChangeRequest.NotFoundError();
                    RequestRunRecorder.RequireMarker(facts.RequesterUserId, marker);
                    var request = await requests.GetForUpdateAsync(command.ChangeRequestId, ct).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
                    if (facts.Version != request.Version || request.Version != command.ExpectedVersion)
                    {
                        throw RequestRunRecorder.VersionConflict();
                    }

                    if (request.Status != ChangeRequestStatus.Failed)
                    {
                        throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only a failed request is retried.");
                    }

                    stack = (request.EnvironmentId, request.StackKey);
                    await RequireStackFreeAsync(request, facts.LatestRunAtUtc, ct).ConfigureAwait(false);
                    var environment = await environments.GetForUpdateAsync(request.EnvironmentId, ct).ConfigureAwait(false) ?? throw ChangeRequest.EnvironmentNotFoundError();
                    await scripts.RequireRunnableAsync(request, environment, ct).ConfigureAwait(false);
                    // The request reopens: an environment edit that saw no open request must fail on the hold, as for a new request.
                    environment.HoldForNewChangeRequest();
                    request.Retry(command.ExpectedVersion, command.CommandKey, facts.Approvals, environment.IsProduction);
                    audit.Add(AuditEntry.RequestRetried(command.CommandKey, marker.UserId, request, time.GetUtcNow()));
                    return new KeyedOutcome(new ChangedRequest(request.Version, request.RequesterUserId), []);
                },
                RequestRunRecorder.VersionConflict,
                cancellationToken).ConfigureAwait(false);
            if (outcome.Changed is { } changed)
            {
                events.PublishRequestChanged(command.ChangeRequestId, changed.Version, changed.RequesterUserId);
            }
        }
        catch (DomainException error) when (error.Code == ChangeRequestErrorCodes.VersionConflict && stack is not null)
        {
            // The open-stack index refused the reopened request: another request took the stack meanwhile.
            var held = stack.Value;
            var now = await requests.GetAsync(command.ChangeRequestId, r => new StatusOf(r.Status), cancellationToken).ConfigureAwait(false);
            if (now?.Status == ChangeRequestStatus.Failed && await requests.AnyOpenOnStackAsync(held.EnvironmentId, held.StackKey, cancellationToken).ConfigureAwait(false))
            {
                throw StackHasOpenRequest();
            }

            throw;
        }
    }

    private async Task RequireStackFreeAsync(ChangeRequest request, DateTimeOffset? latestRunAtUtc, CancellationToken cancellationToken)
    {
        if (await requests.AnyOpenOnStackAsync(request.EnvironmentId, request.StackKey, cancellationToken).ConfigureAwait(false))
        {
            throw StackHasOpenRequest();
        }

        // Running the older bundle again would undo what a newer run of the stack deployed.
        if (latestRunAtUtc is { } since
            && await requests.AnyRunOnStackAfterAsync(request.EnvironmentId, request.StackKey, request.Id, since, cancellationToken).ConfigureAwait(false))
        {
            throw new DomainException(
                ChangeRequestErrorCodes.NewerRunOnStack, DomainErrorKind.Conflict, "Another request was run on this stack after this one; running this version again would undo it.");
        }
    }

    private static DomainException StackHasOpenRequest() =>
        new(ChangeRequestErrorCodes.StackHasOpenRequest, DomainErrorKind.Conflict, "Another open request already changes this stack.");

    private sealed record StatusOf(ChangeRequestStatus Status);

    private sealed record RetryFacts(int RequesterUserId, int Version, int Approvals, DateTimeOffset? LatestRunAtUtc);
}
