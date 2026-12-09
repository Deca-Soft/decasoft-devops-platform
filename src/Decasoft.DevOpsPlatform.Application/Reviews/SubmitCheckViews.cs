using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

public enum SubmitCheckState
{
    NotStarted = 1,
    Running = 2,
    Finished = 3,
}

/// <param name="AnsweredOnVersion">The version whose answer carries to this finding; null for its own answer or none.</param>
public sealed record SubmitCheckFindingDto(
    int FindingId, int Step, string Code, ReviewFindingTier Tier, string Field, bool Disputed, ReviewAnswerKind? AnswerKind, string? AnswerReason, int? AnsweredOnVersion);

/// <param name="NotRun">The reviewer steps that did not run, each with its outcome and reason code.</param>
public sealed record SubmitCheckDto(
    SubmitCheckState State, int? ChainId, int RequestVersion, IReadOnlyList<SubmitCheckFindingDto> Findings, bool NeedsAcknowledgement, bool Unavailable, bool CapReached,
    IReadOnlyList<StepEnd> NotRun, bool CanSubmit);

/// <summary>The requester's view of their draft's submit check (docs/23 §13): must-answer findings first, with their answers.</summary>
public sealed class SubmitCheckViews(RequesterChains chains, IReviewRepository reviews, IAuthorizer authorizer)
{
    /// <exception cref="Domain.Common.DomainException">The refusals of the draft's read.</exception>
    public async Task<SubmitCheckDto> GetAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var own = await chains.LoadAsync(changeRequestId, roles: null, cancellationToken).ConfigureAwait(false);
        if (own.Chain is not { } chain)
        {
            return new SubmitCheckDto(SubmitCheckState.NotStarted, null, own.RequestVersion, [], false, false, false, [], false);
        }

        var findings = await reviews.ListFindingsAsync(chain.Id, cancellationToken).ConfigureAwait(false);
        var answers = await reviews.ListAnswersAsync(changeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        var readiness = SubmitReadiness.Of(chain.Id, chain.Outcomes, findings, answers, await reviews.IsAcknowledgedAsync(chain.Id, cancellationToken).ConfigureAwait(false));
        var listed = readiness.Findings
            .OrderBy(f => f.Finding.Tier == ReviewFindingTier.MustAnswer ? 0 : 1).ThenBy(f => f.Finding.Step).ThenBy(f => f.Finding.Id)
            .Select(f => new SubmitCheckFindingDto(
                f.Finding.Id, f.Finding.Step, f.Finding.Code, f.Finding.Tier, f.Finding.Field, f.Disputed, f.Answer?.Kind, f.Answer?.Reason, f.Carried ? f.Answer!.RequestVersion : null))
            .ToList();
        return new SubmitCheckDto(
            readiness.Finished ? SubmitCheckState.Finished : SubmitCheckState.Running, chain.Id, own.RequestVersion, listed, readiness.NeedsAcknowledgement,
            readiness.Unavailable, readiness.CapReached, readiness.NotRun, readiness.CanSubmit);
    }
}
