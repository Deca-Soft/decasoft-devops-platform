using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Previews;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Pressing Submit for approval on a draft the assistant made starts the submit check (docs/23 §4.4): a completed preview first,
// the caps, step 0 stored, and Send and panel writes refused while the chain is not finished.
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task AChainStartsOnlyOnAVersionWhoseNewestPreviewSucceeded()
    {
        var draft = await SavedDraftAsync("stchk01");

        var refused = await CodeAsync(() => StartCheckAsync(draft.RequestId));
        var chainsBefore = await ChainCountAsync();
        await SucceedPreviewAsync(draft.RequestId, "stchk01");
        var started = await StartCheckAsync(draft.RequestId);

        Assert.AreEqual($"{ChangeRequestErrorCodes.PreviewRequired}|0", $"{refused}|{chainsBefore}");
        Assert.AreEqual($"1|True", $"{started.RequestVersion}|{started.Started}");
        Assert.AreEqual("0:Ran:", string.Join(',', await OutcomesAsync(started.ChainId)));
        Assert.Contains($"|{started.ChainId}|1|Requester1|{AgentTurnStatus.Queued}|", Assert.ContainsSingle(await ReviewTurnsAsync()));
        Assert.AreEqual(1, await ChainStartCountAsync(_requesterId), "The daily cap's counter counted the start.");
    }

    [TestMethod]
    public async Task AStartWhoseCommitAnswerWasLostOrThatIsPressedAgainLeavesOneChainCountedOnce()
    {
        var draft = await SavedDraftAsync("stchk02");
        await SucceedPreviewAsync(draft.RequestId, "stchk02");
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var first = await StartCheckAsync(draft.RequestId, key);
        var again = await StartCheckAsync(draft.RequestId, key);
        var pressedAgain = await StartCheckAsync(draft.RequestId);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{first.ChainId}|{first.ChainId}|False", $"{again.ChainId}|{pressedAgain.ChainId}|{pressedAgain.Started}");
        Assert.AreEqual($"1|1|1", $"{await ChainCountAsync()}|{(await ReviewTurnsAsync()).Count}|{await ChainStartCountAsync(_requesterId)}");
    }

    [TestMethod]
    public async Task PastTheDailyCapTheChainGetsStep0OnlyAndItsReviewersAreLimitReached()
    {
        var draft = await SavedDraftAsync("stchk03");
        await SucceedPreviewAsync(draft.RequestId, "stchk03");
        await SqlAsync($"INSERT INTO [ReviewChainStarts] ([UserId], [Day], [Count]) VALUES ({_requesterId}, '{At:yyyy-MM-dd}', {_limits.MaxReviewChainsPerUserPerDay});");

        var started = await StartCheckAsync(draft.RequestId);

        Assert.AreEqual(
            $"0:Ran:,1:LimitReached:{ReviewErrorCodes.ChainsPerDay},2:LimitReached:{ReviewErrorCodes.ChainsPerDay},3:LimitReached:{ReviewErrorCodes.ChainsPerDay}",
            string.Join(',', await OutcomesAsync(started.ChainId)));
        Assert.IsEmpty(await ReviewTurnsAsync());
        Assert.AreEqual(_limits.MaxReviewChainsPerUserPerDay, await ChainStartCountAsync(_requesterId));
    }

    [TestMethod]
    public async Task PastTheConversationsCompletedChecksANewVersionGetsStep0OnlyWithCapReachedNotCountedForTheDay()
    {
        var draft = await SavedDraftAsync("stchk04");
        await SucceedPreviewAsync(draft.RequestId, "stchk04");
        for (var version = 2; version < 2 + _limits.MaxSubmitChecksPerConversation; version++)
        {
            await SqlAsync(
                $"""
                INSERT INTO [ReviewChains] ([CreationKey], [ChangeRequestId], [RequestVersion], [Side], [Run], [StartedByUserId], [CreatedAtUtc]) VALUES (NEWID(), {draft.RequestId}, {version}, N'Requester', 1, {_requesterId}, SYSUTCDATETIME());
                DECLARE @chain int = SCOPE_IDENTITY();
                INSERT INTO [ReviewStepOutcomes] ([ChainId], [Step], [Outcome], [RefusedFindingCount], [CutCount], [CompletedAtUtc])
                VALUES (@chain, 0, N'Ran', 0, 0, SYSUTCDATETIME()), (@chain, 1, N'Ran', 0, 0, SYSUTCDATETIME()), (@chain, 2, N'Ran', 0, 0, SYSUTCDATETIME()), (@chain, 3, N'NotNeeded', 0, 0, SYSUTCDATETIME());
                """);
        }

        var started = await StartCheckAsync(draft.RequestId);

        Assert.AreEqual(
            $"0:Ran:,1:CapReached:{ReviewErrorCodes.ChecksPerConversation},2:CapReached:{ReviewErrorCodes.ChecksPerConversation},3:CapReached:{ReviewErrorCodes.ChecksPerConversation}",
            string.Join(',', await OutcomesAsync(started.ChainId)));
        Assert.AreEqual(0, await ChainStartCountAsync(_requesterId));
    }

    [TestMethod]
    public async Task Step0sFindingsAreStoredWithTheirTierAndTheDraftsGetToolShowsTheSameProvenance()
    {
        var draft = await SavedDraftAsync("stchk05", typed: "I need a storage account stchk05 in billing dev.");
        await SucceedPreviewAsync(draft.RequestId, "stchk05");

        var started = await StartCheckAsync(draft.RequestId);
        DraftGetResult? got = null;
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
            got = (DraftGetResult)await services.GetServices<IAgentTool>().Single(t => t.Name == DraftsGetTool.ToolName)
                .RunAsync(new NoInput(), new ToolScope(draft.ConversationId, _requesterId), TestContext.CancellationToken));

        Assert.AreEqual(
            $"0:{ReviewFindingCodes.ParameterNotFromRequester}:{ReviewFindingTier.Informational}:sku",
            string.Join(',', await FindingsAsync(started.ChainId)),
            "The account name the requester typed raises nothing; the SKU the assistant chose is a closed value, so informational.");
        Assert.AreEqual(
            "accountName:named_by_requester:False,sku:assistant:False",
            string.Join(',', got!.Draft!.Parameters.Select(p => $"{p.Name}:{p.Provenance}:{p.MatchesAzureText}")));
    }

    [TestMethod]
    public async Task WhileTheChainIsNotFinishedSendAndEveryPanelWriteAreRefusedAndItsStepCannotBeStopped()
    {
        var draft = await SavedDraftAsync("stchk06");
        await SucceedPreviewAsync(draft.RequestId, "stchk06");
        await StartCheckAsync(draft.RequestId);
        var reviewTurn = await InScopeAsync<PlatformDbContext, int>(db => db.Set<AgentTurn>().Where(t => t.Kind == AgentTurnKind.Review).Select(t => t.Id).SingleAsync(TestContext.CancellationToken));

        var send = await CodeAsync(() => AsAsync<AgentChat, MessageSent>(_requesterId, [AppRoles.Requester], c => c.SendAsync(new SendMessage(draft.PublicId, Guid.NewGuid(), "Use another SKU."), TestContext.CancellationToken)));
        var save = await CodeAsync(() => SaveAsync(_requesterId, draft.PublicId, draftVersion: 1));
        var confirm = await CodeAsync(() => AsUserAsync(_requesterId, [AppRoles.Requester], services =>
            services.GetRequiredService<ChatDraftTargets>().ConfirmTargetAsync(new(draft.PublicId, 1, 4812), TestContext.CancellationToken)));
        var stopped = await AsAsync<AgentChat, bool>(_requesterId, [AppRoles.Requester], c => c.StopAsync(draft.PublicId, reviewTurn, TestContext.CancellationToken));

        Assert.AreEqual($"{AgentErrors.ReviewRunning}|{AgentErrors.ReviewRunning}|{AgentErrors.ReviewRunning}|False", $"{send}|{save}|{confirm}|{stopped}");
        Assert.Contains($"|{AgentTurnStatus.Queued}|", Assert.ContainsSingle(await ReviewTurnsAsync()));
    }

    private async Task<(int RequestId, int ConversationId, Guid PublicId)> SavedDraftAsync(string accountName, string? typed = null)
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, accountName);
        var conversationId = await InScopeAsync<PlatformDbContext, int>(db => db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken));
        if (typed is not null)
        {
            await InScopeAsync<IServiceProvider>(async services =>
            {
                services.GetRequiredService<IConversationRepository>().AddMessage(ConversationMessage.Record(
                    Guid.NewGuid(), conversationId, 1, MessageRole.User, MessageOrigin.UserTyped, $$"""[{"type":"text","text":"{{typed}}"}]""", inContext: true, _time.GetUtcNow().AddMinutes(-1)));
                await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            });
        }

        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        return (requestId, conversationId, publicId);
    }

    private async Task SucceedPreviewAsync(int requestId, string accountName)
    {
        var version = (await DetailAsync(requestId)).Versions[^1];
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var run = PreviewRun.Queue(
                Guid.NewGuid(), requestId, version.Number, version.BundleHash, _requesterId, PreviewDeployment.Write(Inputs(requestId, accountName), StackSettings.Default), _time.GetUtcNow());
            run.Start(run.Version, Guid.NewGuid(), _time.GetUtcNow());
            run.Succeed(run.Version, [], _time.GetUtcNow());
            services.GetRequiredService<IPreviewRunRepository>().Add(run);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
    }

    private Task<SubmitCheckStarted> StartCheckAsync(int requestId, Guid? key = null) =>
        AsAsync<SubmitChecks, SubmitCheckStarted>(_requesterId, [AppRoles.Requester], s => s.StartAsync(new StartSubmitCheckCommand(key ?? Guid.NewGuid(), requestId), TestContext.CancellationToken));

    private Task<int> ChainCountAsync() => InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewChain>().CountAsync(TestContext.CancellationToken));

    private Task<int> ChainStartCountAsync(int userId) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<ReviewChainStart>().Where(s => s.UserId == userId).Select(s => s.Count).SumAsync(TestContext.CancellationToken));

    private Task<List<string>> FindingsAsync(int chainId) =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<ReviewFinding>().Where(f => f.ChainId == chainId).OrderBy(f => f.Id).Select(f => new { f.Step, f.Code, f.Tier, f.Field }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(f => $"{f.Step}:{f.Code}:{f.Tier}:{f.Field}"));
}
