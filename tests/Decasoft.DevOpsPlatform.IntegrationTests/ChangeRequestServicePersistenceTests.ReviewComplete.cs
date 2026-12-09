using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// complete for a review step on real SQL (docs/23 §4.4): validation against the version, the findings with their duplicates,
// the step's outcome and the next step in one transaction, and a repeat after a lost commit that writes nothing twice.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string NoFindings = """{"findings":[],"disputes":[]}""";

    [TestMethod]
    public async Task AReviewersValidFindingsAreStoredWithTheirDuplicateOfStep0AndTheStepRanWithItsRefusedCountAndReviewer2Queued()
    {
        var chain = await ChainAtStep0Async("strcp01");
        var step0 = await AddStep0FindingAsync(chain.ChainId, ReviewFindingCodes.ParameterNotFromRequester, "accountName", "strcp01");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        const string Output = """
            {"findings":[
            {"code":"parameter_not_from_requester","field":"accountName","evidenceRefs":[]},
            {"code":"change_larger_than_asked","field":"preview","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"preview"}]},
            {"code":"value_from_azure_text","field":"notADraftField","evidenceRefs":[]}],
            "disputes":[]}
            """;

        var completed = await CompleteReviewAsync(claimed!, Output);

        Assert.IsNull(completed!.Code);
        Assert.AreEqual(
            $"parameter_not_from_requester|accountName|{step0},change_larger_than_asked|preview|",
            string.Join(',', (await FindingRowsAsync(chain.ChainId)).Where(f => f.Step == 1).Select(f => $"{f.Code}|{f.Field}|{f.DuplicateOfFindingId}")));
        Assert.AreEqual("0:Ran:,1:Ran:", string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.AreEqual(1, await RefusedCountAsync(chain.ChainId, step: 1), "The finding on a field the draft does not have is refused and counted.");
        Assert.AreEqual($"{AgentTurnStatus.Completed}|", await TurnEndAsync(claimed!.Turn.TurnId));
        Assert.Contains($"|{chain.ChainId}|2|Requester2|{AgentTurnStatus.Queued}|", (await ReviewTurnsAsync())[^1]);
        Assert.AreEqual(0, await MessageCountAsync(chain.ConversationId), "A review step never writes a conversation message.");
    }

    [TestMethod]
    public async Task TheDatabaseStoresAReviewersFindingThatALaterMessageAsksForAnotherValue()
    {
        var chain = await ChainAtStep0Async("strcp06");
        var finding = ReviewFinding.Record(
            chain.ChainId, 2, ReviewFindingCodes.LaterMessageDiffers, ReviewFindingTier.MustAnswer, "accountName",
            ReviewSubject.Hash(ReviewFindingCodes.LaterMessageDiffers, "accountName", "strcp06"), """[{"kind":"user_message","sequence":1,"toolUseId":null,"path":null}]""");

        await InScopeAsync<PlatformDbContext>(db =>
        {
            db.Add(finding);
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });

        Assert.AreEqual(
            $"{ReviewFindingCodes.LaterMessageDiffers}|accountName|{ReviewFindingTier.MustAnswer}",
            string.Join(',', (await FindingRowsAsync(chain.ChainId)).Where(f => f.Step == 2).Select(f => $"{f.Code}|{f.Field}|{f.Tier}")));
    }

    [TestMethod]
    [DataRow("""{"findings":[]}""")]
    [DataRow("""{"findings":[{"code":"parameter_not_from_requester","field":"accountName"}],"disputes":[]}""")]
    [DataRow("""[]""")]
    public async Task AnOutputThatFailsTheSchemaFailsTheStepWithItsCodeAndTheChainGoesOn(string output)
    {
        var chain = await ChainAtStep0Async("strcp02");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));

        var completed = await CompleteReviewAsync(claimed!, output);

        Assert.AreEqual(ReviewErrorCodes.OutputInvalid, completed!.Code);
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{ReviewErrorCodes.OutputInvalid}", await TurnEndAsync(claimed!.Turn.TurnId));
        Assert.AreEqual($"0:Ran:,1:Failed:{ReviewErrorCodes.OutputInvalid}", string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.IsFalse((await FindingRowsAsync(chain.ChainId)).Any(f => f.Step == 1));
        Assert.HasCount(2, await ReviewTurnsAsync(), "Reviewer 2 always runs.");
    }

    [TestMethod]
    public async Task AReviewCompleteWhoseCommitAnswerWasLostStoresItsFindingsOutcomeAndNextStepOnceAndAnswersTheSameAgain()
    {
        var chain = await ChainAtStep0Async("strcp03");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        const string Output = """{"findings":[{"code":"change_larger_than_asked","field":"preview","evidenceRefs":[{"kind":"draft_field","sequence":null,"toolUseId":null,"path":"preview"}]}],"disputes":[]}""";

        _commits.LoseNextAnswer();
        var first = await CompleteReviewAsync(claimed!, Output);
        var again = await CompleteReviewAsync(claimed!, Output);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual("||", $"{first!.Code}|{again!.Code}|");
        Assert.AreEqual(1, (await FindingRowsAsync(chain.ChainId)).Count(f => f.Step == 1));
        Assert.AreEqual("0:Ran:,1:Ran:", string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.HasCount(2, await ReviewTurnsAsync());
        Assert.AreEqual(2, await InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewStepStart>().CountAsync(TestContext.CancellationToken)));
        Assert.AreEqual(1, await InScopeAsync<PlatformDbContext, int>(db => db.Set<AgentModelCall>().CountAsync(c => c.TurnId == claimed!.Turn.TurnId, TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task AReviewTurnsClaimCarriesItsBuiltInputAndAChatTurnsNone()
    {
        await ChainAtStep0Async("strcp04");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));

        var input = await InScopeAsync<ReviewStepInputs, ReviewClaimInput?>(i => i.ForClaimAsync(claimed!.Turn, TestContext.CancellationToken));
        var chat = await InScopeAsync<ReviewStepInputs, ReviewClaimInput?>(i => i.ForClaimAsync(claimed!.Turn with { ChainId = null, ReviewerRole = null }, TestContext.CancellationToken));

        Assert.IsNull(input!.ErrorCode);
        using var document = JsonDocument.Parse(input.Json!);
        Assert.AreEqual("accountName", document.RootElement.GetProperty("draft").GetProperty("parameters")[0].GetProperty("name").GetString());
        Assert.IsTrue(document.RootElement.TryGetProperty("untrusted", out _), "Reviewer 1 reads the untrusted context.");
        Assert.IsNull(chat);
    }

    [TestMethod]
    public async Task AChatTurnIsLeftToTheChatsComplete()
    {
        var chain = await ChainAtStep0Async("strcp05");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        await SqlAsync($"UPDATE [AgentTurns] SET [Kind] = N'{AgentTurnKind.Chat}' WHERE [Id] = {claimed!.Turn.TurnId};");

        var completed = await CompleteReviewAsync(claimed, NoFindings);

        Assert.IsNull(completed);
        Assert.AreEqual("0:Ran:", string.Join(',', await OutcomesAsync(chain.ChainId)));
    }

    private Task<ModelCallCompleted?> CompleteReviewAsync(ClaimedTurn claimed, string output)
    {
        var content = JsonDocument.Parse(output).RootElement.Clone();
        var usage = JsonDocument.Parse("""{"input_tokens":900,"output_tokens":40}""").RootElement.Clone();
        return InScopeAsync<ReviewStepComplete, ModelCallCompleted?>(complete =>
            complete.CompleteIfReviewAsync(claimed.Ticket, 1, 1, new CompleteModelCall("assistant", content, usage, "end_turn", "claude-opus-5-5"), TestContext.CancellationToken));
    }

    private async Task<int> AddStep0FindingAsync(int chainId, string code, string field, string value)
    {
        var finding = ReviewFinding.Record(chainId, 0, code, ReviewFindingTier.MustAnswer, field, ReviewSubject.Hash(code, field, value), "[]");
        await InScopeAsync<PlatformDbContext>(db =>
        {
            db.Add(finding);
            return db.SaveChangesAsync(TestContext.CancellationToken);
        });
        return finding.Id;
    }

    private Task<List<ReviewFinding>> FindingRowsAsync(int chainId) =>
        InScopeAsync<PlatformDbContext, List<ReviewFinding>>(db => db.Set<ReviewFinding>().Where(f => f.ChainId == chainId).OrderBy(f => f.Step).ThenBy(f => f.Id).ToListAsync(TestContext.CancellationToken));

    private Task<int> RefusedCountAsync(int chainId, int step) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewStepOutcomeRecord>().Where(o => o.ChainId == chainId && o.Step == step).Select(o => o.RefusedFindingCount).SingleAsync(TestContext.CancellationToken));

    private Task<int> MessageCountAsync(int conversationId) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<ConversationMessage>().CountAsync(m => m.ConversationId == conversationId, TestContext.CancellationToken));
}
