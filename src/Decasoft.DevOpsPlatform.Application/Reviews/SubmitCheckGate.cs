using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <summary>
/// Submit's compare-and-set for an assistant's draft (docs/23 §4.4 "Submit"), inside Submit's transaction: the current version's
/// newest chain is finished, every must-answer finding answered and the informational ones acknowledged. Carried answers are stored
/// for this version's findings, and a chain whose reviewers did not all run is recorded as submitted with "AI check unavailable".
/// </summary>
public sealed class SubmitCheckGate(IReviewRepository reviews, IAuditEntryRepository audit, IUnitOfWork unitOfWork, TimeProvider time)
{
    /// <exception cref="DomainException">
    /// <see cref="ReviewErrorCodes.CheckRequired"/> with no chain on the current version; <see cref="Domain.Conversations.AgentErrors.ReviewRunning"/>
    /// until it is finished; <see cref="ReviewErrorCodes.AnswersMissing"/> until it is answered and acknowledged.
    /// </exception>
    internal async Task DemandReadyAsync(ChangeRequest request, Guid commandKey, int actorUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Origin != ChangeRequestOrigin.Assistant)
        {
            return;
        }

        var chains = await reviews.ListChainsAsync(request.Id, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        var chain = RequesterChains.Finished(new OwnChain(request.Id, request.VersionCount, chains.LastOrDefault(c => c.RequestVersion == request.VersionCount)));
        var findings = await reviews.ListFindingsAsync(chain.Id, cancellationToken).ConfigureAwait(false);
        var answers = await reviews.ListAnswersAsync(request.Id, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        var readiness = SubmitReadiness.Of(chain.Id, chain.Outcomes, findings, answers, await reviews.IsAcknowledgedAsync(chain.Id, cancellationToken).ConfigureAwait(false));
        if (!readiness.CanSubmit)
        {
            throw new DomainException(ReviewErrorCodes.AnswersMissing, DomainErrorKind.Rule, "Answer every finding that needs an answer and acknowledge the others before submitting.");
        }

        var subject = new SubmitCheckSubject(request.Id, request.VersionCount, chain.Id);
        var now = time.GetUtcNow();
        foreach (var carried in readiness.Findings.Where(f => f.Carried))
        {
            var answer = ReviewFindingAnswer.CarriedFrom(carried.Finding, carried.Answer!, now)
                ?? throw new InvalidOperationException("Only a typed reason to the same subject is carried.");
            reviews.AddAnswer(answer);
            audit.Add(AgentAuditEntries.SubmitCheckAnswered(
                AgentMessageGate.DerivedKey(commandKey, $"submit_check/carried/{carried.Finding.Id}"), actorUserId, subject, carried.Finding.Id,
                SubmitCheckAnswers.KindCode(answer.Kind, carried: true), SubmitCheckAnswers.ReasonHash(answer.Reason!), answer.CarriedFromAnswerId, now));

            // The ledger is append-only: EF would send two of its rows in one save as a MERGE, which SQL Server refuses there.
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        if (readiness.NotRun.Count > 0)
        {
            audit.Add(AgentAuditEntries.SubmitCheckUnavailableSubmit(
                AgentMessageGate.DerivedKey(commandKey, "submit_check/unavailable_submit"), actorUserId, subject, readiness.NotRun, now));
            await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
