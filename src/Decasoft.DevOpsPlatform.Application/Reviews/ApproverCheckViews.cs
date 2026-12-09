using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <param name="AfterSubmission">A requester-side step run on the approver side: the requester never saw or answered it.</param>
/// <param name="AnswerReason">Written by the requester: untrusted text, shown only as text.</param>
public sealed record ApproverFindingDto(
    int FindingId, ReviewSide Side, bool AfterSubmission, int Step, string Code, ReviewFindingTier Tier, string Field, string? Value, bool Disputed,
    ReviewAnswerKind? AnswerKind, string? AnswerReason);

public sealed record ApproverChainDto(ReviewSide Side, bool AfterSubmission, bool Finished, IReadOnlyList<StepEnd> Outcomes);

/// <param name="RequesterReviewersDidNotRun">No requester-side reviewer ran on this version, so the approver reviews without them.</param>
/// <param name="RequesterCapReached">They did not run because the conversation had used its AI checks; the approver is told that instead.</param>
/// <param name="ConversationIds">The requester's conversations bound to the request: the chain's steps are published on them.</param>
public sealed record ApproverCheckDto(
    int RequestVersion, IReadOnlyList<ApproverFindingDto> Findings, IReadOnlyList<ApproverChainDto> Chains, bool RequesterReviewersDidNotRun, bool RequesterCapReached,
    IReadOnlyList<int> ConversationIds)
{
    public bool Running => Chains.Any(c => !c.Finished);
}

/// <summary>
/// What an approver sees of a submitted assistant draft's checks (docs/23 §4.4 "What the approver sees"): both sides' findings of the
/// version, must answer first, with the requester's answers and every step's outcome; never evidence refs or conversation text.
/// </summary>
public sealed class ApproverCheckViews(
    IChangeRequestRepository requests, IReviewRepository reviews, IConversationRepository conversations, ReviewedVersions versions,
    IVisibleScopeResolver visibility, ICurrentUser user, IAuthorizer authorizer)
{
    /// <returns>Null when the person may not read its parameters (as the page's preview), made it, or it is not a submitted assistant draft.</returns>
    /// <exception cref="Domain.Common.DomainException">Not found when the request is not visible.</exception>
    public async Task<ApproverCheckDto?> GetAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        if (!authorizer.IsAllowed(AppAction.ReadAnyRequestPreview))
        {
            return null;
        }

        var request = await requests.GetVisibleAsync(
            changeRequestId,
            visibility.ResolveRequests(),
            r => new CheckedRequest(r.RequesterUserId, r.Origin, r.Status, r.VersionCount, r.LatestBundleHash),
            cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (request.RequesterUserId == user.UserId || request.Origin != ChangeRequestOrigin.Assistant || request.Status == ChangeRequestStatus.Draft || request.VersionCount < 1)
        {
            return null;
        }

        var requesterRuns = (await reviews.ListChainsAsync(changeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false))
            .Where(c => c.RequestVersion == request.VersionCount).ToList();
        var approverRun = (await reviews.ListChainsAsync(changeRequestId, ReviewSide.Approver, cancellationToken).ConfigureAwait(false))
            .LastOrDefault(c => c.RequestVersion == request.VersionCount);
        var submitted = requesterRuns.LastOrDefault(c => c.StartedByUserId == request.RequesterUserId);
        var shown = new List<(ChainState Chain, ReviewSide Side, bool After)>();
        if (submitted is not null)
        {
            shown.Add((submitted, ReviewSide.Requester, false));
        }

        shown.AddRange(requesterRuns.Where(c => c.StartedByUserId != request.RequesterUserId).Select(c => (c, ReviewSide.Requester, true)));
        if (approverRun is not null)
        {
            shown.Add((approverRun, ReviewSide.Approver, false));
        }

        var answers = await reviews.ListAnswersAsync(changeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        var version = shown.Count == 0 ? null : await versions.LoadAsync(changeRequestId, request.VersionCount, cancellationToken).ConfigureAwait(false);
        var zero = version is null ? null : StepZero.Run(version.StepZero);
        var findings = new List<ApproverFindingDto>();
        var chains = new List<ApproverChainDto>();
        foreach (var (chain, side, after) in shown)
        {
            var chainFindings = await reviews.ListFindingsAsync(chain.Id, cancellationToken).ConfigureAwait(false);
            var readiness = SubmitReadiness.Of(chain.Id, chain.Outcomes, chainFindings, after || side == ReviewSide.Approver ? [] : answers, acknowledged: true);
            chains.Add(new ApproverChainDto(side, after, readiness.Finished, [.. chain.Outcomes.OrderBy(o => o.Step)]));
            findings.AddRange(readiness.Findings.Select(f => new ApproverFindingDto(
                f.Finding.Id, side, after, f.Finding.Step, f.Finding.Code, f.Finding.Tier, f.Finding.Field,
                version is null ? null : FindingSources.ValueOf(f.Finding, version, zero!), f.Disputed, f.Answer?.Kind, f.Answer?.Reason)));
        }

        var bound = await conversations.ListBoundToRequestAsync(changeRequestId, c => new OwnedConversation(c.Id, c.OwnerUserId, c.PublicId), cancellationToken).ConfigureAwait(false);
        var noneRan = !requesterRuns.Any(c => c.Outcomes.Any(o => o.Step >= 1 && o.Outcome == ReviewStepOutcome.Ran));
        var capReached = noneRan && requesterRuns.Any(c => ReviewChainRules.CapReached(c.Outcomes));
        return new ApproverCheckDto(
            request.VersionCount,
            [.. findings.OrderBy(f => f.Tier == ReviewFindingTier.MustAnswer ? 0 : 1).ThenBy(f => f.Side).ThenBy(f => f.Step).ThenBy(f => f.FindingId)],
            chains,
            noneRan && !capReached,
            capReached,
            [.. bound.Where(c => c.OwnerUserId == request.RequesterUserId).Select(c => c.Id)]);
    }
}
