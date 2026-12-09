using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Reviews;

public enum SubmitCheckState
{
    NotStarted = 1,
    Running = 2,
    Finished = 3,
}

/// <param name="AnsweredOnVersion">The version whose answer carries to this finding; null for its own answer or none.</param>
/// <param name="MessageSequence">The chat line of the requester's own conversation the finding refers to; null when none.</param>
public sealed record SubmitCheckFindingDto(
    int FindingId, int Step, string Code, ReviewFindingTier Tier, string Field, bool Disputed, ReviewAnswerKind? AnswerKind, string? AnswerReason, int? AnsweredOnVersion,
    string? Value = null, int? MessageSequence = null);

/// <param name="NotRun">The reviewer steps that did not run, each with its outcome and reason code.</param>
/// <param name="ConversationIds">The requester's conversations bound to the draft: each chain step is published on the one that drafted the version.</param>
/// <param name="ConversationPublicId">The requester's conversation that drafted the checked version, which the findings link to.</param>
public sealed record SubmitCheckDto(
    SubmitCheckState State, int? ChainId, int RequestVersion, IReadOnlyList<SubmitCheckFindingDto> Findings, bool NeedsAcknowledgement, bool Unavailable, bool CapReached,
    IReadOnlyList<StepEnd> NotRun, bool CanSubmit, IReadOnlyList<int> ConversationIds, Guid? ConversationPublicId = null);

internal sealed record OwnedConversation(int Id, int OwnerUserId, Guid PublicId);

/// <summary>
/// The submit check as the request page runs it (docs/23 §13): the requester's view, must-answer findings first with their answers,
/// and the start and the answers, which <see cref="SubmitChecks"/> and <see cref="SubmitCheckAnswers"/> guard as their first step.
/// </summary>
public sealed class SubmitCheckViews(
    RequesterChains chains, IReviewRepository reviews, IConversationRepository conversations, ReviewedVersions versions, IAuthorizer authorizer, SubmitChecks checks, SubmitCheckAnswers answers)
{
    /// <inheritdoc cref="SubmitChecks.StartAsync"/>
    public Task<SubmitCheckStarted> StartAsync(StartSubmitCheckCommand command, CancellationToken cancellationToken) => checks.StartAsync(command, cancellationToken);

    /// <inheritdoc cref="SubmitChecks.OpenForReviewAsync"/>
    public Task<SubmitCheckStarted?> OpenForReviewAsync(OpenForReviewCommand command, CancellationToken cancellationToken) => checks.OpenForReviewAsync(command, cancellationToken);

    /// <inheritdoc cref="SubmitCheckAnswers.AnswerAsync"/>
    public Task AnswerAsync(AnswerFindingCommand command, CancellationToken cancellationToken) => answers.AnswerAsync(command, cancellationToken);

    /// <inheritdoc cref="SubmitCheckAnswers.AcknowledgeAsync"/>
    public Task AcknowledgeAsync(AcknowledgeFindingsCommand command, CancellationToken cancellationToken) => answers.AcknowledgeAsync(command, cancellationToken);

    /// <exception cref="Domain.Common.DomainException">The refusals of the draft's read.</exception>
    public async Task<SubmitCheckDto> GetAsync(int changeRequestId, CancellationToken cancellationToken)
    {
        authorizer.Demand(AppAction.ReadRequests);
        var own = await chains.LoadAsync(changeRequestId, roles: null, cancellationToken).ConfigureAwait(false);
        var bound = await conversations.ListBoundToRequestAsync(changeRequestId, c => new OwnedConversation(c.Id, c.OwnerUserId, c.PublicId), cancellationToken).ConfigureAwait(false);
        var conversationIds = bound.Where(c => c.OwnerUserId == chains.UserId).Select(c => c.Id).ToList();
        if (own.Chain is not { } chain)
        {
            return new SubmitCheckDto(SubmitCheckState.NotStarted, null, own.RequestVersion, [], false, false, false, [], false, conversationIds);
        }

        var findings = await reviews.ListFindingsAsync(chain.Id, cancellationToken).ConfigureAwait(false);
        var answers = await reviews.ListAnswersAsync(changeRequestId, ReviewSide.Requester, cancellationToken).ConfigureAwait(false);
        var readiness = SubmitReadiness.Of(chain.Id, chain.Outcomes, findings, answers, await reviews.IsAcknowledgedAsync(chain.Id, cancellationToken).ConfigureAwait(false));
        var version = readiness.Findings.Count == 0 ? null : await versions.LoadAsync(changeRequestId, own.RequestVersion, cancellationToken).ConfigureAwait(false);
        var zero = version is null ? null : StepZero.Run(version.StepZero);
        var evidence = version is null ? null : await reviews.ListEvidenceAsync(chain.Id, cancellationToken).ConfigureAwait(false);
        var linked = version is not null && version.OwnerUserId == chains.UserId ? bound.FirstOrDefault(c => c.Id == version.ConversationId) : null;
        var listed = readiness.Findings
            .OrderBy(f => f.Finding.Tier == ReviewFindingTier.MustAnswer ? 0 : 1).ThenBy(f => f.Finding.Step).ThenBy(f => f.Finding.Id)
            .Select(f =>
            {
                var value = version is null ? null : FindingSources.ValueOf(f.Finding, version, zero!);
                return new SubmitCheckFindingDto(
                    f.Finding.Id, f.Finding.Step, f.Finding.Code, f.Finding.Tier, f.Finding.Field, f.Disputed, f.Answer?.Kind, f.Answer?.Reason, f.Carried ? f.Answer!.RequestVersion : null,
                    value, linked is null ? null : FindingSources.SequenceOf(f.Finding, evidence!.GetValueOrDefault(f.Finding.Id), value, version!.StepZero.Transcript));
            })
            .ToList();
        return new SubmitCheckDto(
            readiness.Finished ? SubmitCheckState.Finished : SubmitCheckState.Running, chain.Id, own.RequestVersion, listed, readiness.NeedsAcknowledgement,
            readiness.Unavailable, readiness.CapReached, readiness.NotRun, readiness.CanSubmit, conversationIds, linked?.PublicId);
    }
}
