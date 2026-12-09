using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The review chain's turns on real SQL (docs/23 §4.4): the claim filter on (role, PromptVersion), the ticket's session, an
// outcome row on every terminal path, and the agent-review-sweep job.
public sealed partial class ChangeRequestServicePersistenceTests
{
    private const string ChatVersion = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string Reviewer1Version = "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1";
    private const string Reviewer1Newer = "b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1b1";
    private const string Reviewer2Version = "a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2a2";

    private static readonly DateTimeOffset SubmitSession = At.AddHours(-1);

    [TestMethod]
    public async Task AfterStep0TheChainQueuesReviewer1OnTheDraftsConversationWithTheSubmitSessionAndRecordsItsStart()
    {
        var chain = await ChainAtStep0Async("strev01");

        var turn = Assert.ContainsSingle(await ReviewTurnsAsync());
        var start = Assert.ContainsSingle(await InScopeAsync<PlatformDbContext, List<ReviewStepStart>>(db => db.Set<ReviewStepStart>().ToListAsync(TestContext.CancellationToken)));

        Assert.AreEqual($"{chain.ConversationId}|{AgentTurnKind.Review}|{chain.ChainId}|1|Requester1|{AgentTurnStatus.Queued}|{At.AddSeconds(300):O}|{UserRoles.Requester}|{SubmitSession:O}", turn);
        Assert.AreEqual($"{chain.ChainId}|1|{ReviewerRole.Requester1}|32", $"{start.ChainId}|{start.Step}|{start.ReviewerRole}|{start.InputSha256.Length}");
        Assert.AreEqual("0:Ran:", string.Join(',', await OutcomesAsync(chain.ChainId)));
    }

    [TestMethod]
    public async Task AReviewTurnIsClaimedOnlyByAHostOfferingItsRoleAndTheFirstClaimStampsTheVersionTheResumedStepKeeps()
    {
        var chain = await ChainAtStep0Async("strev02");

        var otherRole = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester2", Reviewer2Version, 2048));
        var first = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        _time.Advance(_limits.LeaseDuration + TimeSpan.FromSeconds(1));
        var newerVersion = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Newer, 2048));
        var resumed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));

        Assert.IsNull(otherRole, "No host offering reviewer 1 claimed.");
        Assert.AreEqual($"{chain.ChainId}|{ReviewerRole.Requester1}|1", $"{first!.Turn.ChainId}|{first.Turn.ReviewerRole}|{first.Turn.Attempt}");
        Assert.IsNull(newerVersion, "A stamped step runs only under the prompt it started with.");
        Assert.AreEqual($"{first.Turn.TurnId}|2", $"{resumed!.Turn.TurnId}|{resumed.Turn.Attempt}");
        Assert.AreEqual(Reviewer1Version, await TurnPromptVersionAsync(first.Turn.TurnId));
        Assert.AreEqual(SubmitSession, first.Ticket.SessionIssuedAtUtc, "The ticket carries the session that pressed Submit.");
    }

    [TestMethod]
    public async Task AReviewStepWhoseStampedVersionRetiredFailsWithItsOutcomeAndTheChainGoesOnToReviewer2()
    {
        var chain = await ChainAtStep0Async("strev03");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));
        _time.Advance(_limits.LeaseDuration + TimeSpan.FromSeconds(1));
        await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester2", Reviewer2Version, 2048), new ReviewerPrompt("Requester1", Reviewer1Newer, 2048));
        _time.Advance(AgentNewTurnCheck.RetiredAfter);

        await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Newer, 2048));

        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.PromptVersionRetired}", await TurnEndAsync(claimed!.Turn.TurnId));
        Assert.AreEqual($"0:Ran:,1:Failed:{AgentErrors.PromptVersionRetired}", string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.Contains($"|{chain.ChainId}|2|Requester2|{AgentTurnStatus.Queued}|", (await ReviewTurnsAsync())[^1]);
    }

    [TestMethod]
    [DataRow(AgentTurnStatus.TimedOut, null, "Failed:agent.turn_timed_out", true)]
    [DataRow(AgentTurnStatus.Refused, null, "Failed:agent.model_refused", true)]
    [DataRow(AgentTurnStatus.Failed, "agent.limit_refused", "LimitReached:agent.limit_refused", true)]
    [DataRow(AgentTurnStatus.Failed, "agent.review_input_too_large", "LimitReached:agent.review_input_too_large", true, DisplayName = "An input too large when rebuilt at claim, as at enqueue")]
    [DataRow(AgentTurnStatus.Failed, "agent.model_failed", "Failed:agent.model_failed", true)]
    [DataRow(AgentTurnStatus.Completed, null, "Failed:agent.review_output_missing", true)]
    [DataRow(AgentTurnStatus.Failed, "auth.session_ended", "Failed:auth.session_ended", false)]
    public async Task AFinishedReviewStepWritesItsOutcomeInTheFinishTransaction(AgentTurnStatus status, string? code, string outcome, bool goesOn)
    {
        var chain = await ChainAtStep0Async("strev04");
        var claimed = await ClaimReviewAsync(Guid.NewGuid(), new ReviewerPrompt("Requester1", Reviewer1Version, 2048));

        await InScopeAsync<AgentTurnFinish>(f => f.FinishAsync(claimed!.Ticket, new FinishTurn(status, code, null), TestContext.CancellationToken));

        var expected = goesOn
            ? $"0:Ran:,1:{outcome}"
            : $"0:Ran:,1:{outcome},2:{outcome},3:{outcome}";
        Assert.AreEqual(expected, string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.HasCount(goesOn ? 2 : 1, await ReviewTurnsAsync(), goesOn ? "Reviewer 2 always runs." : "A session that ended ends the chain.");
        Assert.AreEqual(1, await StepVersionAsync(chain.ChainId, 1), $"Reviewer 1's outcome records the version it ran under: {Reviewer1Version}.");
    }

    [TestMethod]
    public async Task AReviewStepPastItsDeadlineIsNotFinishedAtAClaimOrBySweepAndAfterReviewer2WithNoFindingReviewer3IsNotNeeded()
    {
        var chain = await ChainAtStep0Async("strev05");
        _time.Advance(_limits.ReviewStepDeadline + TimeSpan.FromSeconds(1));

        await ClaimReviewAsync(Guid.NewGuid());
        _time.Advance(_limits.ReviewStepDeadline + TimeSpan.FromSeconds(1));
        var swept = await InScopeAsync<ReviewSweep, IReadOnlyList<int>>(s => s.RunAsync(TestContext.CancellationToken));

        Assert.AreEqual($"{chain.ConversationId}", string.Join(',', swept));
        Assert.AreEqual(
            $"0:Ran:,1:NotFinished:{AgentErrors.TurnInterrupted},2:NotFinished:{AgentErrors.TurnInterrupted},3:NotNeeded:",
            string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.IsTrue((await ReviewTurnsAsync()).All(t => t.Contains($"|{AgentTurnStatus.Interrupted}|", StringComparison.Ordinal)), "No step is left active.");
    }

    [TestMethod]
    public async Task TheSweepIsDueOnlyOnceAQueuedReviewStepIsPastItsDeadline()
    {
        var idle = await InScopeAsync<ReviewSweep, bool>(s => s.IsDueAsync(TestContext.CancellationToken));
        await ChainAtStep0Async("strev08");
        var beforeDeadline = await InScopeAsync<ReviewSweep, bool>(s => s.IsDueAsync(TestContext.CancellationToken));
        _time.Advance(_limits.ReviewStepDeadline + TimeSpan.FromSeconds(1));

        var afterDeadline = await InScopeAsync<ReviewSweep, bool>(s => s.IsDueAsync(TestContext.CancellationToken));

        Assert.AreEqual("False|False|True", $"{idle}|{beforeDeadline}|{afterDeadline}");
    }

    [TestMethod]
    public async Task ASweepWhoseCommitAnswerWasLostWritesOneOutcomeAndQueuesTheNextStepOnce()
    {
        var chain = await ChainAtStep0Async("strev06");
        _time.Advance(_limits.ReviewStepDeadline + TimeSpan.FromSeconds(1));

        _commits.LoseNextAnswer();
        await InScopeAsync<ReviewSweep, IReadOnlyList<int>>(s => s.RunAsync(TestContext.CancellationToken));

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"0:Ran:,1:NotFinished:{AgentErrors.TurnInterrupted}", string.Join(',', await OutcomesAsync(chain.ChainId)));
        Assert.HasCount(2, await ReviewTurnsAsync());
        Assert.AreEqual(2, await InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewStepStart>().CountAsync(TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task TheSweepEndsAtMost20OverdueStepsARun()
    {
        var chain = await ChainAtStep0Async("strev07");

        // More overdue steps on conversations of their own; the chain's rows are not this test's subject.
        await InScopeAsync<IServiceProvider>(async services =>
        {
            var conversations = services.GetRequiredService<IConversationRepository>();
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            for (var i = 0; i < ReviewSweep.MaxPerRun; i++)
            {
                var conversation = Conversation.Start(Guid.NewGuid(), _requesterId, _time.GetUtcNow());
                conversations.Add(conversation);
                await unitOfWork.SaveAsync(TestContext.CancellationToken);
                conversations.AddTurn(AgentTurn.QueueReview(
                    Guid.NewGuid(), conversation.Id, chain.ChainId, 1, "Requester1", _time.GetUtcNow().AddSeconds(300), _time.GetUtcNow(), UserRoles.Requester, SubmitSession));
                await unitOfWork.SaveAsync(TestContext.CancellationToken);
            }
        });

        _time.Advance(_limits.ReviewStepDeadline + TimeSpan.FromSeconds(1));
        var first = await InScopeAsync<ReviewSweep, IReadOnlyList<int>>(s => s.RunAsync(TestContext.CancellationToken));
        var second = await InScopeAsync<ReviewSweep, IReadOnlyList<int>>(s => s.RunAsync(TestContext.CancellationToken));

        Assert.AreEqual($"{ReviewSweep.MaxPerRun}|1", $"{first.Count}|{second.Count}");
    }

    private async Task<(int ChainId, int ConversationId, int RequestId)> ChainAtStep0Async(string accountName)
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, accountName);
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        var conversationId = await InScopeAsync<PlatformDbContext, int>(db => db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken));
        var chainId = 0;
        await InScopeAsync<IServiceProvider>(services =>
        {
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            return unitOfWork.ExecuteInTransactionAsync(
                async ct =>
                {
                    var chain = ReviewChain.Start(Guid.NewGuid(), requestId, 1, ReviewSide.Requester, 1, _requesterId, _time.GetUtcNow());
                    services.GetRequiredService<IReviewRepository>().AddChain(chain);
                    await unitOfWork.SaveAsync(ct);
                    chainId = chain.Id;
                    await services.GetRequiredService<ReviewStepEnds>().RecordAsync(
                        new ReviewStepContext(chain.Id, conversationId, UserRoles.Requester, SubmitSession), new StepEnd(0, ReviewStepOutcome.Ran, null), null, 0, 0, ct);
                },
                TestContext.CancellationToken);
        });
        return (chainId, conversationId, requestId);
    }

    private Task<ClaimedTurn?> ClaimReviewAsync(Guid claimKey, params ReviewerPrompt[] reviewers) =>
        InScopeAsync<AgentTurnClaims, ClaimedTurn?>(c => c.ClaimOnceAsync(new ClaimRequest(claimKey, ChatVersion, 4_096, null, reviewers), TestContext.CancellationToken));

    private Task<List<string>> ReviewTurnsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<AgentTurn>().Where(t => t.Kind == AgentTurnKind.Review).OrderBy(t => t.Id)
                .Select(t => new { t.ConversationId, t.Kind, t.ChainId, t.Step, t.ReviewerRole, t.Status, t.DeadlineUtc, t.SenderRoles, t.SenderSessionIssuedAtUtc })
                .ToListAsync(TestContext.CancellationToken))
                .ConvertAll(t => $"{t.ConversationId}|{t.Kind}|{t.ChainId}|{t.Step}|{t.ReviewerRole}|{t.Status}|{t.DeadlineUtc:O}|{t.SenderRoles}|{t.SenderSessionIssuedAtUtc:O}"));

    private Task<List<string>> OutcomesAsync(int chainId) =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<ReviewStepOutcomeRecord>().Where(o => o.ChainId == chainId).OrderBy(o => o.Step).Select(o => new { o.Step, o.Outcome, o.ReasonCode }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(o => $"{o.Step}:{o.Outcome}:{o.ReasonCode}"));

    private Task<int> StepVersionAsync(int chainId, int step) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewStepOutcomeRecord>().CountAsync(o => o.ChainId == chainId && o.Step == step && o.PromptVersion == Reviewer1Version, TestContext.CancellationToken));

    private Task<string?> TurnPromptVersionAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, string?>(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.PromptVersion).SingleAsync(TestContext.CancellationToken));

    private Task<string> TurnEndAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, string>(async db =>
            (await db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => new { t.Status, t.ErrorCode }).SingleAsync(TestContext.CancellationToken)) is var t ? $"{t.Status}|{t.ErrorCode}" : "");
}
