using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Each step of a requester-side chain has its agent.submit_check entry before it and again with its outcome (docs/23 §7).
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task AChainStartWritesStep0sEntriesAndReviewer1sStartEntryWithItsTurnAndInputHash()
    {
        var draft = await SavedDraftAsync("stled01");
        await SucceedPreviewAsync(draft.RequestId, "stled01");

        var started = await StartCheckAsync(draft.RequestId);
        var entries = await StepEntriesAsync(started.ChainId);
        var step1Start = await InScopeAsync<PlatformDbContext, ReviewStepStart>(db => db.Set<ReviewStepStart>().SingleAsync(s => s.ChainId == started.ChainId, TestContext.CancellationToken));
        var step1Entry = (await LedgerAsync()).Single(a => a.Action == AgentAuditEntries.SubmitCheckAction && a.ReviewChainId == started.ChainId && a.ReviewStep == 1);

        Assert.AreEqual(
            $"0|started||-|{_requesterId},0|ok|Ran|-|{_requesterId},1|started||{step1Start.TurnId}|{_requesterId}",
            string.Join(',', entries));
        Assert.Contains($"\"inputSha256\":\"{Convert.ToHexStringLower(step1Start.InputSha256)}\"", step1Entry.ChangeJson!);
        Assert.AreEqual(draft.ConversationId, step1Entry.ConversationId);
    }

    [TestMethod]
    public async Task PastTheDailyCapEveryReviewerHasAnEntryWithItsOutcomeAndNoStartEntry()
    {
        var draft = await SavedDraftAsync("stled02");
        await SucceedPreviewAsync(draft.RequestId, "stled02");
        await SqlAsync($"INSERT INTO [ReviewChainStarts] ([UserId], [Day], [Count]) VALUES ({_requesterId}, '{At:yyyy-MM-dd}', {_limits.MaxReviewChainsPerUserPerDay});");

        var started = await StartCheckAsync(draft.RequestId);

        var limit = $"{ReviewErrorCodes.ChainsPerDay}|{ReviewStepOutcome.LimitReached}|-|{_requesterId}";
        Assert.AreEqual(
            $"0|started||-|{_requesterId},1|{limit},2|{limit},3|{limit},0|ok|Ran|-|{_requesterId}",
            string.Join(',', await StepEntriesAsync(started.ChainId)));
    }

    [TestMethod]
    public async Task AReviewersCompleteWritesItsOutcomeEntryWithPromptVersionAndCountsAndReviewer2sStartEntry()
    {
        var chain = await ChainAtStep0Async("stled03");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        const string Output = """
            {"findings":[
            {"code":"change_larger_than_asked","field":"preview","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"preview"}]},
            {"code":"value_from_azure_text","field":"notADraftField","evidenceRefs":[]}],
            "disputes":[]}
            """;

        await CompleteReviewAsync(claimed!, Output);
        var step1End = (await LedgerAsync()).Single(a => a.ReviewChainId == chain.ChainId && a.ReviewStep == 1 && a.ReviewOutcome is not null);

        Assert.AreEqual($"ok|Ran|{Reviewer1Version}", $"{step1End.OutcomeCode}|{step1End.ReviewOutcome}|{step1End.ReviewerPromptVersion}");
        Assert.Contains("\"findingCount\":1,\"refusedFindingCount\":1", step1End.ChangeJson!);
        Assert.StartsWith("2|started||", (await StepEntriesAsync(chain.ChainId))[^1]);
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostWritesEachStepEntryOnce()
    {
        var draft = await SavedDraftAsync("stled04");
        await SucceedPreviewAsync(draft.RequestId, "stled04");
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var first = await StartCheckAsync(draft.RequestId, key);
        await StartCheckAsync(draft.RequestId, key);

        Assert.AreEqual(1, _commits.Lost);
        Assert.HasCount(3, await StepEntriesAsync(first.ChainId));
    }

    private async Task<List<string>> StepEntriesAsync(int chainId) =>
        (await LedgerAsync())
            .Where(a => a.Action == AgentAuditEntries.SubmitCheckAction && a.ReviewChainId == chainId)
            .Select(a => $"{a.ReviewStep}|{a.OutcomeCode}|{a.ReviewOutcome}|{a.AgentTurnId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}|{a.ActorUserId}")
            .ToList();
}
