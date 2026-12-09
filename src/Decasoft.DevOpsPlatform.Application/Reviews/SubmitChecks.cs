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

/// <param name="Started">False when the version already had a chain that is running, completed, or had a reviewer run.</param>
public sealed record SubmitCheckStarted(int ChainId, int RequestVersion, bool Started);

/// <summary>What the chain start reads of the request; checked by <see cref="SubmitChecks"/> before the start's transaction.</summary>
public sealed record ChainStartRequest(Guid CreationKey, int ChangeRequestId, int RequestVersion, string? BundleHash, int UserId, UserRoles Roles, DateTimeOffset? SessionIssuedAtUtc);

internal sealed record CheckedRequest(int RequesterUserId, ChangeRequestOrigin Origin, ChangeRequestStatus Status, int VersionCount, string? LatestBundleHash);

/// <summary>
/// Pressing <b>Submit for approval</b> on a request the assistant drafted starts the submit check on its current version
/// (docs/23 §4.4 "The requester's answers"). Only its requester starts it, with the session the ticket of every step carries.
/// </summary>
public sealed class SubmitChecks(IChangeRequestRepository requests, ReviewChainStarter starter, IActionGuard guard, IVisibleScopeResolver visibility, ICurrentUser user)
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
        await unitOfWork.ExecuteInTransactionAsync(
            async ct => started = await StartInTransactionAsync(request, ct).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        return started ?? throw new InvalidOperationException("The unit of work returned without running the operation.");
    }

    private async Task<SubmitCheckStarted> StartInTransactionAsync(ChainStartRequest request, CancellationToken cancellationToken)
    {
        if (await reviews.FindChainByCreationKeyAsync(request.CreationKey, cancellationToken).ConfigureAwait(false) is { } same)
        {
            return same.ChangeRequestId == request.ChangeRequestId && same.RequestVersion == request.RequestVersion && same.StartedByUserId == request.UserId && same.Side == ReviewSide.Requester
                ? new SubmitCheckStarted(same.Id, same.RequestVersion, Started: true)
                : throw new DomainException(ChangeRequestErrorCodes.CreationKeyInUse, DomainErrorKind.Conflict, "The creation key belongs to another command.");
        }

        var version = await versions.LoadAsync(request.ChangeRequestId, request.RequestVersion, cancellationToken).ConfigureAwait(false)
            ?? throw new DomainException(ReviewErrorCodes.NotDraftedByAssistant, DomainErrorKind.Rule, "No conversation of the requester drafted this version.");
        if (version.PreviewStatus != PreviewRunStatus.Succeeded || !string.Equals(version.PreviewBundleHash, request.BundleHash, StringComparison.Ordinal))
        {
            throw new DomainException(ChangeRequestErrorCodes.PreviewRequired, DomainErrorKind.Rule, "A version is checked once its newest preview has succeeded (docs/23 §4.4).");
        }

        var chains = await reviews.ListChainsAsync(request.ChangeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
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
        if (chains.Count(c => ReviewChainRules.IsCompleted(c.Outcomes)) >= limits.MaxSubmitChecksPerConversation)
        {
            reviewersSkipped = new StepEnd(0, ReviewStepOutcome.CapReached, ReviewErrorCodes.ChecksPerConversation);
        }
        else if (!await reviews.TryCountChainStartAsync(request.UserId, DateOnly.FromDateTime(now.UtcDateTime), limits.MaxReviewChainsPerUserPerDay, cancellationToken).ConfigureAwait(false))
        {
            reviewersSkipped = new StepEnd(0, ReviewStepOutcome.LimitReached, ReviewErrorCodes.ChainsPerDay);
        }

        var chain = ReviewChain.Start(request.CreationKey, request.ChangeRequestId, request.RequestVersion, ReviewSide.Requester, (latest?.Run ?? 0) + 1, request.UserId, now);
        reviews.AddChain(chain);
        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        foreach (var finding in StepZero.Run(version.StepZero).Findings.DistinctBy(f => Convert.ToHexString(f.SubjectSha256)))
        {
            reviews.AddFinding(ReviewFinding.Record(chain.Id, 0, finding.Code, finding.Tier, finding.Field, finding.SubjectSha256, NoEvidence));
        }

        for (var step = 1; reviewersSkipped is not null && step <= ReviewChainRules.LastStep; step++)
        {
            reviews.AddOutcome(ReviewStepOutcomeRecord.Record(chain.Id, reviewersSkipped with { Step = step }, promptVersion: null, 0, 0, now));
        }

        await unitOfWork.SaveAsync(cancellationToken).ConfigureAwait(false);
        await steps.RecordAsync(
            new ReviewStepContext(chain.Id, version.ConversationId, request.Roles, request.SessionIssuedAtUtc),
            new StepEnd(0, ReviewStepOutcome.Ran, null),
            promptVersion: null,
            refusedFindingCount: 0,
            cutCount: 0,
            cancellationToken).ConfigureAwait(false);
        return new SubmitCheckStarted(chain.Id, request.RequestVersion, Started: true);
    }
}
