using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

/// <param name="CommandKey">Created by the page once per click; it keys the ledger entry.</param>
/// <param name="Reason">The typed confirmation; ignored for <paramref name="YesProduction"/>.</param>
public sealed record AnswerFindingCommand(Guid CommandKey, int ChangeRequestId, int FindingId, string? Reason, bool YesProduction);

/// <param name="ChainId">The chain the page showed: an acknowledgement never applies to a chain the person did not see.</param>
public sealed record AcknowledgeFindingsCommand(Guid CommandKey, int ChangeRequestId, int ChainId);

/// <summary>The requester's own draft and its current version's newest requester-side chain.</summary>
internal sealed record OwnChain(int ChangeRequestId, int RequestVersion, ChainState? Chain);

/// <summary>Reads the draft a submit-check command acts on: the requester's own, still a draft, drafted by the assistant.</summary>
public sealed class RequesterChains(IChangeRequestRepository requests, IReviewRepository reviews, IVisibleScopeResolver visibility, ICurrentUser user)
{
    internal int UserId => user.UserId;

    /// <param name="roles">The roles the action guard verified; null for a read, which uses the session's.</param>
    internal async Task<OwnChain> LoadAsync(int changeRequestId, IReadOnlyCollection<string>? roles, CancellationToken cancellationToken)
    {
        var request = await requests.GetVisibleAsync(
            changeRequestId,
            roles is null ? visibility.ResolveRequests() : visibility.ResolveRequests(roles),
            r => new CheckedRequest(r.RequesterUserId, r.Origin, r.Status, r.VersionCount, r.LatestBundleHash),
            cancellationToken).ConfigureAwait(false) ?? throw ChangeRequest.NotFoundError();
        if (request.RequesterUserId != user.UserId)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotRequester, DomainErrorKind.Forbidden, "Only the person who made a request answers its check.");
        }

        if (request.Status != ChangeRequestStatus.Draft || request.Origin != ChangeRequestOrigin.Assistant || request.VersionCount < 1)
        {
            throw new DomainException(ChangeRequestErrorCodes.NotAllowedInStatus, DomainErrorKind.Rule, "Only an assistant's draft that is not submitted yet is checked.");
        }

        var chains = await reviews.ListChainsAsync(changeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        return new OwnChain(changeRequestId, request.VersionCount, chains.LastOrDefault(c => c.RequestVersion == request.VersionCount));
    }

    /// <exception cref="DomainException"><see cref="ReviewErrorCodes.CheckRequired"/> with no chain; <see cref="AgentErrors.ReviewRunning"/> until it is finished.</exception>
    internal static ChainState Finished(OwnChain own) =>
        own.Chain is not { } chain
            ? throw new DomainException(ReviewErrorCodes.CheckRequired, DomainErrorKind.Rule, "The draft is checked before it is submitted.")
            : ReviewChainRules.IsFinished(chain.Outcomes) ? chain : throw AgentErrors.ReviewRunningError();
}

/// <summary>
/// The requester's answers to a finished chain (docs/23 §4.4 "The requester's answers"): a confirmed reason or <b>Yes, production</b>
/// per must-answer finding, and one acknowledgement of the informational ones, each with its ledger entry. A repeat changes nothing.
/// </summary>
public sealed class SubmitCheckAnswers(
    RequesterChains chains, IReviewRepository reviews, IAuditEntryRepository audit, IUnitOfWork unitOfWork, ISecretScanner secrets, IActionGuard guard, TimeProvider time)
{
    private const int Rounds = 2;

    /// <exception cref="DomainException">
    /// The refusals of the draft's read; <see cref="ReviewErrorCodes.AnswerInvalid"/> for a finding that takes no answer of its own;
    /// <see cref="ReviewErrorCodes.ProductionNeedsButton"/>; <see cref="ReviewErrorCodes.AlreadyAnswered"/> for a different second answer;
    /// <see cref="ChangeRequestErrorCodes.ReasonHoldsSecret"/> and the scan's other refusals.
    /// </exception>
    public async Task AnswerAsync(AnswerFindingCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        var reason = command.YesProduction ? null : command.Reason?.Trim() ?? string.Empty;
        if (reason is { Length: > 0 and <= ReviewFindingAnswer.ReasonMaxLength })
        {
            new SecretScanRefusal(ChangeRequestErrorCodes.ReasonHoldsSecret, ChangeRequestErrorCodes.ReasonScanTooLong, ChangeRequestErrorCodes.ReasonScanOutOfTime)
                .Demand(secrets.Scan(reason), "the reason");
        }

        await KeyedAsync(command.CommandKey, async ct =>
        {
            var own = await chains.LoadAsync(command.ChangeRequestId, roles, ct).ConfigureAwait(false);
            var chain = RequesterChains.Finished(own);
            var finding = (await reviews.ListFindingsAsync(chain.Id, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Id == command.FindingId)
                ?? throw new DomainException(ReviewErrorCodes.AnswerInvalid, DomainErrorKind.Validation, "The finding is not one of the draft's current check.");
            var now = time.GetUtcNow();
            var answer = reason is null ? ReviewFindingAnswer.YesProduction(finding, chains.UserId, now) : ReviewFindingAnswer.WithReason(finding, chains.UserId, reason, now);
            var existing = (await reviews.ListAnswersAsync(own.ChangeRequestId, ReviewSide.Requester, ct).ConfigureAwait(false)).FirstOrDefault(a => a.Finding.Id == finding.Id);
            if (existing is not null)
            {
                return existing.Kind == answer.Kind && existing.UserId == answer.UserId && existing.CarriedFromAnswerId is null && string.Equals(existing.Reason, answer.Reason, StringComparison.Ordinal)
                    ? false
                    : throw new DomainException(ReviewErrorCodes.AlreadyAnswered, DomainErrorKind.Conflict, "The finding already has another answer.");
            }

            reviews.AddAnswer(answer);
            audit.Add(AgentAuditEntries.SubmitCheckAnswered(
                command.CommandKey, chains.UserId, new SubmitCheckSubject(own.ChangeRequestId, own.RequestVersion, chain.Id), finding.Id, KindCode(answer.Kind, carried: false),
                answer.Reason is null ? null : ReasonHash(answer.Reason), carriedFromAnswerId: null, now));
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <exception cref="DomainException">
    /// The refusals of the draft's read; <see cref="ReviewErrorCodes.AnswerInvalid"/> when the chain is not the draft's current one or
    /// has no informational finding.
    /// </exception>
    public async Task AcknowledgeAsync(AcknowledgeFindingsCommand command, CancellationToken cancellationToken)
    {
        var roles = await guard.DemandAsync(AppAction.DraftRequest, cancellationToken).ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(command);
        await KeyedAsync(command.CommandKey, async ct =>
        {
            var own = await chains.LoadAsync(command.ChangeRequestId, roles, ct).ConfigureAwait(false);
            var chain = RequesterChains.Finished(own);
            var count = ReviewChainRules.Shown(await reviews.ListFindingsAsync(chain.Id, ct).ConfigureAwait(false))
                .Count(s => s.Finding.NeedsOwnAnswer && s.Finding.Tier == ReviewFindingTier.Informational);
            if (chain.Id != command.ChainId || count == 0)
            {
                throw new DomainException(ReviewErrorCodes.AnswerInvalid, DomainErrorKind.Validation, "Only the current check's informational findings are acknowledged.");
            }

            if (await reviews.IsAcknowledgedAsync(chain.Id, ct).ConfigureAwait(false))
            {
                return false;
            }

            var now = time.GetUtcNow();
            reviews.AddInformationalAck(ReviewInformationalAck.Record(chain.Id, chains.UserId, now));
            audit.Add(AgentAuditEntries.SubmitCheckInformationalAck(command.CommandKey, chains.UserId, new SubmitCheckSubject(own.ChangeRequestId, own.RequestVersion, chain.Id), count, now));
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static string KindCode(ReviewAnswerKind kind, bool carried) =>
        carried ? "carried" : kind == ReviewAnswerKind.ProductionConfirmed ? "production_confirmed" : "reason";

    internal static byte[] ReasonHash(string reason) => SHA256.HashData(Encoding.UTF8.GetBytes(reason));

    /// <summary>
    /// The write is looked up before it is made, so a repeat after a lost commit returns; a duplicate key is read again once, since a
    /// second tab's same answer may have committed first, and then means another command holds the key.
    /// </summary>
    private async Task KeyedAsync(Guid commandKey, Func<CancellationToken, Task<bool>> write, CancellationToken cancellationToken)
    {
        if (commandKey == Guid.Empty)
        {
            throw new DomainException(ChangeRequestErrorCodes.CreationKeyRequired, DomainErrorKind.Validation, "An answer needs its command key.");
        }

        for (var round = 1; ; round++)
        {
            try
            {
                await unitOfWork.ExecuteInTransactionAsync(
                    async ct =>
                    {
                        if (await write(ct).ConfigureAwait(false))
                        {
                            await unitOfWork.SaveAsync(ct).ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DomainException error) when (error.Code == PersistenceErrorCodes.DuplicateKey)
            {
                if (round == Rounds)
                {
                    throw CommandKeys.InUse();
                }
            }
        }
    }
}
