using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Blueprints;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Deployments;
using Decasoft.DevOpsPlatform.Domain.Requests;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// The person saves the chat's draft as a request through the form's own services (docs/23 §6.1), and "Create v2 with the
// assistant" proposes the next version of the same request.
public sealed partial class ChangeRequestServicePersistenceTests
{
    [TestMethod]
    public async Task SavingADraftMakesAnAssistantRequestWithItsProvenanceAQueuedPreviewAndBindsTheConversation()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat01");

        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        var again = await SaveAsync(_requesterId, publicId, draftVersion: 1);

        var row = await InScopeAsync<PlatformDbContext, string>(async db =>
        {
            var request = await db.Set<ChangeRequest>().AsNoTracking().Include(r => r.Versions).ThenInclude(v => v.Parameters).SingleAsync(r => r.Id == requestId, TestContext.CancellationToken);
            var conversation = await db.Set<Conversation>().AsNoTracking().SingleAsync(c => c.PublicId == publicId, TestContext.CancellationToken);
            var previews = await db.Set<Domain.Previews.PreviewRun>().CountAsync(p => p.ChangeRequestId == requestId, TestContext.CancellationToken);
            var parameters = string.Join(',', request.Versions.Single().Parameters.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => $"{p.Name}:{p.Provenance}"));
            return $"{request.Origin}|{request.VersionCount}|{parameters}|{previews}|{conversation.DraftChangeRequestId}|{conversation.Draft!.Saved}";
        });
        Assert.AreEqual(requestId, again, "A repeated Save finds the request it made.");
        Assert.AreEqual($"{ChangeRequestOrigin.Assistant}|1|accountName:Assistant,sku:Assistant|1|{requestId}|{new DraftSaved(1, requestId, 1)}", row);
    }

    [TestMethod]
    public async Task ADraftWithATargetThePersonHasNotConfirmedIsNotSaved()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat02", targets: [4812]);

        Assert.AreEqual(DraftErrorCodes.TargetsUnconfirmed, await CodeAsync(() => SaveAsync(_requesterId, publicId, draftVersion: 1)));

        await AsUserAsync(_requesterId, [AppRoles.Requester], services =>
            services.GetRequiredService<ChatDraftTargets>().ConfirmTargetAsync(new(publicId, 1, 4812), TestContext.CancellationToken));
        Assert.IsGreaterThan(0, await SaveAsync(_requesterId, publicId, draftVersion: 1));
    }

    [TestMethod]
    public async Task CreateV2WithTheAssistantContinuesTheRequestersConversationAndSavesTheNextVersionOfTheSameRequest()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat03");
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);

        var outsider = await CodeAsync(() => StartV2Async(_outsiderId, requestId, [AppRoles.Approver]));
        var started = await StartV2Async(_requesterId, requestId);
        await ProposeAsync(started, basedOn: 1, "stchat03", sku: "Standard_ZRS");
        var saved = await SaveAsync(_requesterId, started, draftVersion: 2);

        Assert.AreEqual(ChangeRequestErrorCodes.NotRequester, outsider);
        Assert.AreEqual(publicId, started, "The requester's open conversation bound to the request goes on.");
        Assert.AreEqual(requestId, saved);
        Assert.HasCount(2, (await DetailAsync(requestId)).Versions);
    }

    [TestMethod]
    public async Task CreateV2WithTheAssistantOnAFormRequestIsRefused()
    {
        var requestId = await CreateAsync(Guid.NewGuid(), "stchat06");
        await AddVersionAsync(requestId, Guid.NewGuid(), "stchat06");

        Assert.AreEqual(Domain.Reviews.ReviewErrorCodes.NotDraftedByAssistant, await CodeAsync(() => StartV2Async(_requesterId, requestId)));
    }

    [TestMethod]
    public async Task CreateV2OnARequestWithoutAConversationStartsOneBoundToIt()
    {
        var requestId = await DraftsAsync(_requesterId, s => s.CreateAsync(
            new(Guid.NewGuid(), _environmentId, BlueprintRegistry.StoragePrivate.Key, "stchat04", ChangeRequestOrigin.Assistant), TestContext.CancellationToken));
        await AddVersionAsync(requestId, Guid.NewGuid(), "stchat04");
        var key = Guid.NewGuid();

        var started = await StartV2Async(_requesterId, requestId, key: key);
        var again = await StartV2Async(_requesterId, requestId, key: key);

        Assert.AreEqual(started, again);
        Assert.AreEqual(requestId, await InScopeAsync<PlatformDbContext, int?>(db => db.Set<Conversation>().Where(c => c.PublicId == started).Select(c => c.DraftChangeRequestId).SingleAsync(TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task AVersionMadeInTheFormAfterTheDraftWasBasedOnTheRequestIsNotOverwrittenBySaveDraft()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat10");
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        await ProposeAsync(publicId, basedOn: 1, "stchat10", sku: "Standard_ZRS");
        await AddVersionAsync(requestId, Guid.NewGuid(), "stchat10");

        var afterFormEdit = await CodeAsync(() => SaveAsync(_requesterId, publicId, draftVersion: 2));
        var started = await StartV2Async(_requesterId, requestId);
        var afterCreateV2 = await SaveAsync(_requesterId, started, draftVersion: 2);

        Assert.AreEqual(DraftErrorCodes.RequestEditedElsewhere, afterFormEdit, "The form's version 2 is not silently followed by the chat's draft.");
        Assert.AreEqual($"{publicId}|{requestId}|3", $"{started}|{afterCreateV2}|{(await DetailAsync(requestId)).Versions.Count}", "Create v2 bases the draft on the request as it is now.");
    }

    [TestMethod]
    public async Task SaveDraftAfterTheRequestWasSubmittedSavesTheNextVersionInTheSameConversation()
    {
        var draft = await SavedDraftAsync("stchat11");
        await SucceedPreviewAsync(draft.RequestId, "stchat11");
        var chain = await StartCheckAsync(draft.RequestId);
        await FinishOutcomesAsync(chain.ChainId, Domain.Reviews.ReviewStepOutcome.Ran, Domain.Reviews.ReviewStepOutcome.Ran);
        await AnswerAllAsync(draft.RequestId, chain.ChainId);
        await SubmitDraftAsync(draft.RequestId);
        await ProposeAsync(draft.PublicId, basedOn: 1, "stchat11", sku: "Standard_ZRS");

        var saved = await SaveAsync(_requesterId, draft.PublicId, draftVersion: 2);

        Assert.AreEqual($"{draft.RequestId}|2", $"{saved}|{(await DetailAsync(draft.RequestId)).Versions.Count}", "Submit moved the request's Version, not its version number.");
    }

    [TestMethod]
    public async Task ASaveWhoseVersionWasAddedBeforeItStoppedIsFinishedByTheNextSaveNotRefusedAsAnEditElsewhere()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat12");
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        await ProposeAsync(publicId, basedOn: 1, "stchat12", sku: "Standard_ZRS");
        await DraftsAsync(_requesterId, async s => await s.AddVersionAsync(
            new(AgentMessageGate.DerivedKey(publicId, "save/2/version"), requestId, await VersionOfAsync(requestId)), Inputs(requestId, "stchat12", sku: "Standard_ZRS"), StackSettings.Default, TestContext.CancellationToken));

        var saved = await SaveAsync(_requesterId, publicId, draftVersion: 2);

        Assert.AreEqual($"{requestId}|2", $"{saved}|{(await DetailAsync(requestId)).Versions.Count}", "The version the stopped save added is its own, and none is added twice.");
    }

    [TestMethod]
    public async Task ThePanelTellsARunningCheckFromTheAssistantAnswering()
    {
        var answering = await ConversationWithDraftAsync(_requesterId, "stchat14");
        await QueueChatTurnAsync(answering);
        var checking = await SavedDraftAsync("stchat15");
        await SucceedPreviewAsync(checking.RequestId, "stchat15");
        await StartCheckAsync(checking.RequestId);

        var chat = await PanelAsync(answering);
        var review = await PanelAsync(checking.PublicId);

        Assert.AreEqual("True|False;True|True", $"{chat.TurnActive}|{chat.ReviewRunning};{review.TurnActive}|{review.ReviewRunning}");
    }

    [TestMethod]
    public async Task CreateV2FromAPageThatShowedAnOlderVersionNumberIsRefused()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat13");
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        await AddVersionAsync(requestId, Guid.NewGuid(), "stchat13");

        var stale = await CodeAsync(() => StartV2Async(_requesterId, requestId, versionNumber: 1));
        var stored = await InScopeAsync<PlatformDbContext, int?>(db => db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.DraftRequestVersionCount).SingleAsync(TestContext.CancellationToken));

        Assert.AreEqual(ChangeRequestErrorCodes.VersionConflict, stale);
        Assert.AreEqual(1, stored, "The refused start leaves the draft based on the version it was.");
    }

    [TestMethod]
    public async Task SaveDraftAndConfirmAreRefusedWhileAChatTurnIsActiveAndNoRequestIsMade()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat08", targets: [4812]);
        await QueueChatTurnAsync(publicId);

        var confirm = await CodeAsync(() => AsUserAsync(_requesterId, [AppRoles.Requester], services =>
            services.GetRequiredService<ChatDraftTargets>().ConfirmTargetAsync(new(publicId, 1, 4812), TestContext.CancellationToken)));
        var save = await CodeAsync(() => SaveAsync(_requesterId, publicId, draftVersion: 1));

        Assert.AreEqual($"{DraftErrorCodes.TurnActive}|{DraftErrorCodes.TurnActive}", $"{confirm}|{save}");
        Assert.AreEqual(0, await InScopeAsync<PlatformDbContext, int>(db => db.Set<ChangeRequest>().CountAsync(r => r.StackName.Contains("stchat08"), TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task ASaveThatFailsAfterCreatingTheRequestLeavesItBoundToTheConversation()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat09");
        await ProposeAsync(publicId, basedOn: 1, "stchat09", sku: "Not_A_Sku");

        var refused = await CodeAsync(() => SaveAsync(_requesterId, publicId, draftVersion: 2));
        await ProposeAsync(publicId, basedOn: 2, "stchat09");
        var saved = await SaveAsync(_requesterId, publicId, draftVersion: 3);

        var made = await InScopeAsync<PlatformDbContext, List<int>>(db => db.Set<ChangeRequest>().Where(r => r.StackName.Contains("stchat09")).Select(r => r.Id).ToListAsync(TestContext.CancellationToken));
        Assert.AreNotEqual(string.Empty, refused);
        Assert.AreEqual($"{saved}", string.Join(',', made), "The second save goes on with the request the first one made: none is left unbound.");
    }

    [TestMethod]
    public async Task TheSubmitCheckReadsTheDraftAsSavedNotAProposalTheModelMadeAfterTheSave()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat07", targets: [4812]);
        await AsUserAsync(_requesterId, [AppRoles.Requester], services =>
            services.GetRequiredService<ChatDraftTargets>().ConfirmTargetAsync(new(publicId, 1, 4812), TestContext.CancellationToken));
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        await ProposeAsync(publicId, basedOn: 1, "stchat07", targets: [4813], summary: "Another account.");

        var reviewed = await InScopeAsync<Application.Reviews.ReviewedVersions, Application.Reviews.ReviewedVersion?>(v => v.LoadAsync(requestId, 1, TestContext.CancellationToken));

        Assert.AreEqual(
            "4812|4812|A storage account.",
            $"{string.Join(',', reviewed!.StepZero.Targets.Select(t => t.ResourceRef))}|{string.Join(',', reviewed.Draft.Targets.Select(t => t.ResourceRef))}|{reviewed.Draft.Summary}");
    }

    // DOP-163: the preview summary and the explain tool read the saved version's newest run, Delete changes included, on SQL.
    [TestMethod]
    public async Task DraftsGetAndExplainFindingReadTheSavedVersionsPreviewOnSql()
    {
        var publicId = await ConversationWithDraftAsync(_requesterId, "stchat05");
        var requestId = await SaveAsync(_requesterId, publicId, draftVersion: 1);
        var version = (await DetailAsync(requestId)).Versions[^1];
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var run = Domain.Previews.PreviewRun.Queue(
                Guid.NewGuid(), requestId, version.Number, version.BundleHash, _requesterId, Application.Previews.PreviewDeployment.Write(Inputs(requestId, "stchat05"), Domain.Deployments.StackSettings.Default), _time.GetUtcNow());
            run.Start(run.Version, Guid.NewGuid(), _time.GetUtcNow());
            run.Succeed(run.Version, [new("/subscriptions/x/resourceGroups/rg-billing-dev/providers/Microsoft.Storage/storageAccounts/stold01", Domain.Previews.PreviewChangeKind.Delete)], _time.GetUtcNow());
            services.GetRequiredService<Domain.Previews.IPreviewRunRepository>().Add(run);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });
        var conversationId = await InScopeAsync<PlatformDbContext, int>(db => db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken));
        var scope = new Application.Conversations.Tools.ToolScope(conversationId, _requesterId);

        string preview = string.Empty, detail = string.Empty;
        await AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var tools = services.GetServices<Application.Conversations.Tools.IAgentTool>().ToList();
            var got = (Application.Conversations.Tools.DraftGetResult)await tools.Single(t => t.Name == Application.Conversations.Tools.DraftsGetTool.ToolName)
                .RunAsync(new Application.Conversations.Tools.NoInput(), scope, TestContext.CancellationToken);
            var p = got.Draft!.Preview;
            preview = $"{p.Status}|{p.Delete.Value}|{p.Replace.Value}|{p.Counts!["delete"]}|{p.Findings.Single().Code}";
            var explain = tools.Single(t => t.Name == Application.Conversations.Tools.DraftsExplainFindingTool.ToolName);
            var input = new Application.Conversations.Tools.ExplainFindingInput(p.Findings.Single().FindingId);
            Assert.IsNull(await explain.CheckAsync(input, scope, TestContext.CancellationToken));
            detail = ((Application.Conversations.Tools.ExplainFindingResult)await explain.RunAsync(input, scope, TestContext.CancellationToken)).Untrusted.Detail!;
        });

        Assert.AreEqual($"succeeded|yes|not_checked|1|{Application.Conversations.Tools.DraftFindings.DeleteCode}", preview);
        Assert.EndsWith("/storageAccounts/stold01", detail, StringComparison.Ordinal);
    }

    private async Task<Guid> ConversationWithDraftAsync(int ownerId, string accountName, IReadOnlyList<int>? targets = null)
    {
        var publicId = Guid.Empty;
        await AsUserAsync(ownerId, [AppRoles.Requester], async services =>
        {
            var conversation = Conversation.Start(Guid.NewGuid(), ownerId, _time.GetUtcNow());
            services.GetRequiredService<IConversationRepository>().Add(conversation);
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
            publicId = conversation.PublicId;
        });
        await ProposeAsync(publicId, basedOn: 0, accountName, targets: targets);
        return publicId;
    }

    // As the propose tool's write does, straight on the aggregate: the tool's own path has its tests.
    private Task ProposeAsync(Guid publicId, int basedOn, string accountName, string sku = "Standard_LRS", IReadOnlyList<int>? targets = null, string summary = "A storage account.") =>
        AsUserAsync(_requesterId, [AppRoles.Requester], async services =>
        {
            var db = services.GetRequiredService<PlatformDbContext>();
            var conversation = await db.Set<Conversation>().AsTracking().SingleAsync(c => c.PublicId == publicId, TestContext.CancellationToken);
            conversation.ProposeDraft(
                basedOn,
                new DraftProposal(
                    BlueprintRegistry.StoragePrivate.Key, 1, _projectId, _environmentId, "billing", "dev", false,
                    [new DraftParameter("accountName", accountName, DraftValueSource.Assistant), new DraftParameter("sku", sku, DraftValueSource.Assistant)],
                    targets ?? [], summary, []),
                _time.GetUtcNow());
            await services.GetRequiredService<IUnitOfWork>().SaveAsync(TestContext.CancellationToken);
        });

    private Task QueueChatTurnAsync(Guid publicId) =>
        InScopeAsync<PlatformDbContext>(async db =>
        {
            var conversationId = await db.Set<Conversation>().Where(c => c.PublicId == publicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken);
            db.Add(AgentTurn.QueueChat(Guid.NewGuid(), conversationId, _time.GetUtcNow().AddMinutes(5), _time.GetUtcNow()));
            await db.SaveChangesAsync(TestContext.CancellationToken);
        });

    private Task<int> SaveAsync(int userId, Guid publicId, int draftVersion) =>
        AsAsync<ChatDraftRequests, int>(userId, [AppRoles.Requester], s => s.SaveDraftAsync(new(publicId, draftVersion), TestContext.CancellationToken));

    private Task<ChatDraftPanelDto> PanelAsync(Guid publicId) =>
        AsAsync<ChatDraftViews, ChatDraftPanelDto>(_requesterId, [AppRoles.Requester], s => s.GetAsync(publicId, TestContext.CancellationToken));

    private async Task<Guid> StartV2Async(int userId, int requestId, string[]? roles = null, Guid? key = null, int? versionNumber = null)
    {
        var shown = versionNumber ?? (await DetailAsync(requestId)).Summary.VersionCount;
        return await AsAsync<ChatDraftStarts, Guid>(userId, roles ?? [AppRoles.Requester], s => s.StartAsync(new(key ?? Guid.NewGuid(), requestId, shown), TestContext.CancellationToken));
    }
}
