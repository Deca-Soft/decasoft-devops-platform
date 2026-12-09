using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <param name="CreationKey">Created by the page once per click: a retried start finds the chain its first attempt made.</param>
public sealed record StartSubmitCheckCommand(Guid CreationKey, int ChangeRequestId);

/// <param name="CreationKey">Created by the page once per open: a retried open finds the chain its first attempt made.</param>
public sealed record OpenForReviewCommand(Guid CreationKey, int ChangeRequestId);

/// <param name="Started">False when the version already had a chain that is running, completed, or had a reviewer run.</param>
public sealed record SubmitCheckStarted(int ChainId, int RequestVersion, bool Started);

/// <summary>What the chain start reads of the request; checked by <see cref="SubmitChecks"/> before the start's transaction.</summary>
/// <param name="Side">Approver for the approver-side chain; Requester also when an approver runs the requester-side steps that did not run.</param>
public sealed record ChainStartRequest(
    Guid CreationKey, int ChangeRequestId, int RequestVersion, string? BundleHash, int UserId, UserRoles Roles, DateTimeOffset? SessionIssuedAtUtc, ReviewSide Side = ReviewSide.Requester);

internal sealed record CheckedRequest(int RequesterUserId, ChangeRequestOrigin Origin, ChangeRequestStatus Status, int VersionCount, string? LatestBundleHash);

/// <summary>
/// Pressing <b>Submit for approval</b> on a request the assistant drafted starts the submit check on its current version
/// (docs/23 §4.4 "The requester's answers"). Only its requester starts it, with the session the ticket of every step carries. An approver opening the submitted version starts the approver-side chain.
/// </summary>
public sealed class SubmitChecks(
    IChangeRequestRepository requests, IReviewRepository reviews, ReviewChainStarter starter, IActionGuard guard, IVisibleScopeResolver visibility, ICurrentUser user)
{
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.NotRequester"/>;
    /// <see cref="ChangeRequestErrorCodes.NotAllowedInStatus"/> unless the request is a draft; <see cref="ReviewErrorCodes.NotDraftedByAssistant"/>;
    /// the refusals of <see cref="ReviewChainStarter.StartAsync"/>.
    /// </exception>
    public async Task<SubmitCheckStarted> StartAsync(StartSubmitCheckCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        if (command.CreationKey == Guid.Empty)
        {
            throw new DomainException(ChangeRequestErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A submit check needs its creation key.");
        }

        var request = await requests.GetVisibleAsync(
            command.ChangeRequestId,
            visibility.ResolveRequests(roles),
            r => new CheckedRequest(r.RequesterUserId, r.Origin, r.Status, r.VersionCount, r.LatestBundleHash),
            cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (request.RequesterUserId != user.UserId)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotRequester, DomainErrorKind.Forbidden, "Only the person who made a request submits it.");
        }

        if (request.Status != ChangeRequestStatus.Draft || request.VersionCount < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only a draft request with a version is checked before it is submitted.");
        }

        if (request.Origin != ChangeRequestOrigin.Assistant)
        {
            throw new DomainException(ReviewErrorCodes.NotDraftedByAssistant, DomainErrorKind.Rule, "Only a request the assistant drafted is checked against the requester's words.");
        }

        return await starter.StartAsync(
            new ChainStartRequest(command.CreationKey, command.ChangeRequestId, request.VersionCount, request.LatestBundleHash, user.UserId, SignInRoles.From(roles), user.SessionIssuedAtUtc),
            cancellationToken).ConfigureAwait(false);
    }

    /// <returns>The chain started or already there; null when none starts now: the request is not a submitted one the assistant drafted, a requester-side run is still going, or the assistant answers in the draft's conversation.</returns>
    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.NotFound"/>; <see cref="ChangeRequestErrorCodes.ApproverIsRequester"/> for the request's requester;
    /// the refusals of <see cref="ReviewChainStarter.StartAsync"/> other than an active turn.
    /// </exception>
    /// <summary>
    /// An approver opening a submitted version starts the approver-side chain, with that approver as the ticket user (docs/23 §4.4
    /// "The approver side gets the same chain"), once per version. When no requester-side reviewer ran on it, those steps run first,
    /// once, as the requester-side chain's next run started by the approver; the approver-side chain starts at a later open.
    /// </summary>
    public async Task<SubmitCheckStarted?> OpenForReviewAsync(OpenForReviewCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.ApproveRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        if (command.CreationKey == Guid.Empty)
        {
            throw new DomainException(ChangeRequestErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "A review start needs its creation key.");
        }

        var request = await requests.GetVisibleAsync(
            command.ChangeRequestId,
            visibility.ResolveRequests(roles),
            r => new CheckedRequest(r.RequesterUserId, r.Origin, r.Status, r.VersionCount, r.LatestBundleHash),
            cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (request.RequesterUserId == user.UserId)
        {
            throw new DomainException(ChangeRequestErrorCodes.ApproverIsRequester, DomainErrorKind.Forbidden, "A requester never reviews their own request as its approver.");
        }

        if (request.Status != ChangeRequestStatus.Submitted || request.Origin != ChangeRequestOrigin.Assistant || request.VersionCount < 1)
        {
            return null;
        }

        var requesterRuns = (await reviews.ListChainsAsync(command.ChangeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false))
            .Where(c => c.RequestVersion == request.VersionCount)
            .ToList();
        if (requesterRuns.Any(c => !ReviewChainRules.IsFinished(c.Outcomes)))
        {
            return null;
        }

        // Once only: a run the approver side already started is not run again, however it ended; nor one the conversation's cap stopped.
        var side = requesterRuns.Count > 0
            && ReviewChainRules.MayRunAgain(requesterRuns[^1].Outcomes)
            && !ReviewChainRules.CapReached(requesterRuns[^1].Outcomes)
            && requesterRuns.All(c => c.StartedByUserId == request.RequesterUserId)
            ? ReviewSide.Requester
            : ReviewSide.Approver;
        if (side == ReviewSide.Approver
            && (await reviews.ListChainsAsync(command.ChangeRequestId, ReviewSide.Approver, cancellationToken).ConfigureAwait(false)).LastOrDefault(c => c.RequestVersion == request.VersionCount) is { } existing)
        {
            // Every open of the page calls this; a second approver-side run would spend the approver's daily cap again.
            return new SubmitCheckStarted(existing.Id, existing.RequestVersion, Started: false);
        }

        try
        {
            return await starter.StartAsync(
                new ChainStartRequest(command.CreationKey, command.ChangeRequestId, request.VersionCount, request.LatestBundleHash, user.UserId, SignInRoles.From(roles), user.SessionIssuedAtUtc, side),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == AgentErrors.TurnActive)
        {
            return null;
        }
    }
}

/// <summary>
/// One transaction inserts the chain, raises the daily cap's counter, writes step 0's findings and outcome, and queues step 1's
/// turn (docs/23 §4.4). Past a cap the chain is still inserted with step 0 only. Called by <see cref="SubmitChecks"/> only.
/// </summary>
public sealed class ReviewChainStarter(
    IReviewRepository reviews, ReviewedVersions versions, ReviewStepEnds steps, IConversationRepository conversations, IUnitOfWork unitOfWork, AgentLimits limits, TimeProvider time)
{
    public const string NoEvidence = "[]";

    /// <exception cref="DomainException">
    /// <see cref="ChangeRequestErrorCodes.CreationKeyInUse"/> for another command's key; <see cref="ReviewErrorCodes.NotDraftedByAssistant"/>
    /// when no conversation drafted the version; <see cref="ChangeRequestErrorCodes.PreviewRequired"/> until the version's newest
    /// preview succeeded; <see cref="AgentErrors.TurnActive"/> while the assistant answers in the draft's conversation.
    /// </exception>
    public async Task<SubmitCheckStarted> StartAsync(ChainStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        SubmitCheckStarted? started = null;
        try
        {
            await StartOnceAsync(request, s => started = s, cancellationToken).ConfigureAwait(false);
        }
        catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
        {
            // Another start of the same version took its run number first; run again to read that chain.
            await StartOnceAsync(request, s => started = s, cancellationToken).ConfigureAwait(false);
        }

        return started ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private Task StartOnceAsync(ChainStartRequest request, Action<SubmitCheckStarted> done, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(async ct => done(await StartInTransactionAsync(request, ct).ConfigureAwait(false)), cancellationToken);

    private async Task<SubmitCheckStarted> StartInTransactionAsync(ChainStartRequest request, CancellationToken cancellationToken)
    {
        if (await reviews.FindChainByCreationKeyAsync(request.CreationKey, cancellationToken).ConfigureAwait(false) is { } same)
        {
            return same.ChangeRequestId == request.ChangeRequestId && same.RequestVersion == request.RequestVersion && same.StartedByUserId == request.UserId && same.Side == request.Side
                ? new SubmitCheckStarted(same.Id, same.RequestVersion, Started: true)
                : throw new DomainException(ChangeRequestErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "The creation key belongs to another command.");
        }

        var version = await versions.LoadAsync(request.ChangeRequestId, request.RequestVersion, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(ReviewErrorCodes.NotDraftedByAssistant, DomainErrorKind.Rule, "No conversation of the requester drafted this version.");
        if (version.PreviewStatus != PreviewRunStatus.Succeeded || !string.Equals(version.PreviewBundleHash, request.BundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.PreviewRequired, DomainErrorKind.Rule, "A version is checked once its newest preview has succeeded (docs/23 §4.4).");
        }

        var chains = await reviews.ListChainsAsync(request.ChangeRequestId, request.Side, cancellationToken).ConfigureAwait(false);
        var latest = chains.LastOrDefault(c => c.RequestVersion == request.RequestVersion);
        if (latest is not null && !ReviewChainRules.MayRunAgain(latest.Outcomes))
        {
            return new SubmitCheckStarted(latest.Id, request.RequestVersion, Started: false);
        }

        if (await conversations.GetLatestTurnAsync(version.ConversationId, t => new LatestTurnState(t.Kind, t.Status), cancellationToken).ConfigureAwait(false)
            is { Status: AgentTurnStatus.Queued or AgentTurnStatus.Running })
        {
            throw AgentErrors.TurnActiveError();
        }

        var now = time.GetUtcNow();
        StepEnd? reviewersSkipped = null;
        if (request.Side == ReviewSide.Requester
            && (await reviews.ListRequesterOutcomesOfConversationAsync(version.ConversationId, cancellationToken).ConfigureAwait(false)).Count(ReviewChainRules.IsCompleted)
                >= limits.MaxSubmitChecksPerConversation)
        {
            reviewersSkipped = new StepEnd(0, ReviewStepOutcome.CapReached, ReviewErrorCodes.ChecksPerConversation);
        }
        else if (!await reviews.TryCountChainStartAsync(request.UserId, DateOnly.FromDateTime(now.UtcDateTime), limits.MaxReviewChainsPerUserPerDay, cancellationToken).ConfigureAwait(false))
        {
            reviewersSkipped = new StepEnd(0, ReviewStepOutcome.LimitReached, ReviewErrorCodes.ChainsPerDay);
        }

        var chain = ReviewChain.Start(request.CreationKey, request.ChangeRequestId, request.RequestVersion, request.Side, (latest?.Run ?? 0) + 1, request.UserId, now);
        reviews.AddChain(chain);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        var context = new ReviewStepContext(chain.Id, version.ConversationId, request.Roles, request.SessionIssuedAtUtc);
        await steps.BeginAsync(context, reviewersSkipped, cancellationToken).ConfigureAwait(false);
        foreach (var finding in StepZero.Run(version.StepZero).Findings.DistinctBy(f => Convert.ToHexString(f.SubjectSha256)))
        {
            reviews.AddFinding(ReviewFinding.Record(chain.Id, 0, finding.Code, finding.Tier, finding.Field, finding.SubjectSha256, NoEvidence));
        }

        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        await steps.RecordAsync(
            context,
            new StepEnd(0, ReviewStepOutcome.Ran, null),
            promptVersion: null,
            refusedFindingCount: 0,
            cutCount: 0,
            cancellationToken).ConfigureAwait(false);
        return new SubmitCheckStarted(chain.Id, request.RequestVersion, Started: true);
    }
}
