using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Submit's compare-and-set over the submit check on real SQL (docs/23 §4.4 "Submit"; DOP-164 part E): no submit before the chain
// is finished and answered, carried answers stored with the submit, and "AI check unavailable" recorded when reviewers did not run.
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task AnAssistantsDraftIsSubmittedOnlyOnceItsCheckFinishedAndEveryFindingIsAnsweredAndAcknowledged()
    {
        var draft = await SavedDraftAsync("stsub01");
        await SucceedPreviewAsync(draft.RequestId, "stsub01");

        var unchecked_ = await CodeAsync(() => SubmitDraftAsync(draft.RequestId));
        var chain = await StartCheckAsync(draft.RequestId);
        var running = await CodeAsync(() => SubmitDraftAsync(draft.RequestId));
        await FinishOutcomesAsync(chain.ChainId, ReviewStepOutcome.Ran, ReviewStepOutcome.Ran);
        await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags", "copied");
        await AddFindingAsync(chain.ChainId, ReviewFindingCodes.ParameterNotFromRequester, ReviewFindingTier.Informational, "sku", "Standard_LRS");
        var unanswered = await CodeAsync(() => SubmitDraftAsync(draft.RequestId));
        await AnswerAllAsync(draft.RequestId, chain.ChainId);
        await SubmitDraftAsync(draft.RequestId);

        Assert.AreEqual(
            $"{ReviewErrorCodes.CheckRequired}|{AgentErrors.ReviewRunning}|{ReviewErrorCodes.AnswersMissing}",
            $"{unchecked_}|{running}|{unanswered}");
        Assert.AreEqual(ChangeRequestStatus.Submitted, (await DetailAsync(draft.RequestId)).Summary.Status);
        Assert.IsFalse((await LedgerAsync()).Any(a => a.Action == AgentAuditEntries.SubmitCheckUnavailableSubmitAction), "Every reviewer ran.");
    }

    [TestMethod]
    public async Task AnEarlierChainsReasonIsCarriedAndStoredOnceWithASubmitWhoseCommitAnswerWasLostAndTheUnavailableStepsAreRecorded()
    {
        var draft = await SavedDraftAsync("stsub02");
        await SucceedPreviewAsync(draft.RequestId, "stsub02");
        var first = await StartCheckAsync(draft.RequestId);
        await FinishOutcomesAsync(first.ChainId, ReviewStepOutcome.NotFinished, ReviewStepOutcome.NotFinished);
        var answered = await AddFindingAsync(first.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags", "copied");
        await AnswerAllAsync(draft.RequestId, first.ChainId);
        var second = await StartCheckAsync(draft.RequestId);
        await FinishOutcomesAsync(second.ChainId, ReviewStepOutcome.Failed, ReviewStepOutcome.NotFinished);
        var carriedTo = await AddFindingAsync(second.ChainId, ReviewFindingCodes.ValueFromAzureText, ReviewFindingTier.MustAnswer, "tags", "copied");
        await AnswerAllAsync(draft.RequestId, second.ChainId, except: carriedTo);
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        await SubmitDraftAsync(draft.RequestId, key);

        Assert.AreEqual(1, _commits.Lost);
        Assert.IsTrue(second.Started && second.ChainId != first.ChainId, "No reviewer ran in the first chain, so the version is checked again.");
        var rootAnswer = await InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewFindingAnswer>().Where(a => a.FindingId == answered).Select(a => a.Id).SingleAsync(TestContext.CancellationToken));
        var carried = await InScopeAsync<PlatformDbContext, List<int?>>(db => db.Set<ReviewFindingAnswer>().Where(a => a.FindingId == carriedTo).Select(a => a.CarriedFromAnswerId).ToListAsync(TestContext.CancellationToken));
        Assert.AreEqual($"{rootAnswer}", string.Join(',', carried));
        var ledger = await LedgerAsync();
        Assert.AreEqual(1, ledger.Count(a => a.Action == AgentAuditEntries.SubmitCheckAnsweredAction && a.OutcomeCode == "carried"));
        var unavailable = Assert.ContainsSingle(ledger.Where(a => a.Action == AgentAuditEntries.SubmitCheckUnavailableSubmitAction));
        Assert.Contains($"\"chainId\":{second.ChainId}", unavailable.ChangeJson!);
        Assert.Contains("\"step\":1,\"outcome\":\"Failed\"", unavailable.ChangeJson!);
        Assert.AreEqual(ChangeRequestStatus.Submitted, (await DetailAsync(draft.RequestId)).Summary.Status);
    }

    private async Task SubmitDraftAsync(int requestId, Guid? key = null) =>
        await DraftsAsync(_requesterId, async s => await s.SubmitAsync(new(key ?? Guid.NewGuid(), requestId, await VersionOfAsync(requestId)), TestContext.CancellationToken));

    private async Task FinishOutcomesAsync(int chainId, ReviewStepOutcome reviewer1, ReviewStepOutcome reviewer2)
    {
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Interrupted}' WHERE [ChainId] = {chainId} AND [Status] IN (N'{AgentTurnStatus.Queued}', N'{AgentTurnStatus.Running}');");
        await InScopeAsync<PlatformDbContext>(db =>
        {
            db.Add(ReviewStepOutcomeRecord.Record(chainId, End(1, reviewer1), null, 0, 0, _time.GetUtcNow()));
            db.Add(ReviewStepOutcomeRecord.Record(chainId, End(2, reviewer2), null, 0, 0, _time.GetUtcNow()));
            db.Add(ReviewStepOutcomeRecord.Record(chainId, new StepEnd(3, ReviewStepOutcome.NotNeeded, null), null, 0, 0, _time.GetUtcNow()));
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });

        static StepEnd End(int step, ReviewStepOutcome outcome) =>
            new(step, outcome, outcome switch
            {
                ReviewStepOutcome.Ran => null,
                ReviewStepOutcome.NotFinished => ReviewErrorCodes.TurnInterrupted,
                _ => ReviewErrorCodes.OutputMissing,
            });
    }

    private async Task AnswerAllAsync(int requestId, int chainId, int? except = null)
    {
        var findings = await InScopeAsync<PlatformDbContext, List<ReviewFinding>>(db => db.Set<ReviewFinding>().Where(f => f.ChainId == chainId).OrderBy(f => f.Id).ToListAsync(TestContext.CancellationToken));
        foreach (var finding in findings.Where(f => f.Tier == ReviewFindingTier.MustAnswer && f.DuplicateOfFindingId is null && f.DisputesFindingId is null && f.Id != except))
        {
            var production = ReviewFindingCodes.IsProduction(finding.Code);
            await AnswersAsync(a => a.AnswerAsync(new(Guid.NewGuid(), requestId, finding.Id, production ? null : "Checked.", production), TestContext.CancellationToken));
        }

        if (findings.Any(f => f.Tier == ReviewFindingTier.Informational))
        {
            await AnswersAsync(a => a.AcknowledgeAsync(new(Guid.NewGuid(), requestId, chainId), TestContext.CancellationToken));
        }
    }
}
