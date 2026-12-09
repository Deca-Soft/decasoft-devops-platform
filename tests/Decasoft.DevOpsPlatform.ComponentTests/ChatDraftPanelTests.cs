using Bunit;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Conversations;

namespace Decasoft.DevOpsPlatform.ComponentTests;

/// <summary>The proposal panel beside the assistant's chat: the draft from the database and its Confirm and Save draft buttons (DOP-165; docs/23 §13).</summary>
[TestClass]
public sealed class ChatDraftPanelTests : ComponentTest
{
    private const int ConversationId = 41;
    private const int DraftVersion = 3;
    private const int ResourceRef = 77;
    private static readonly Guid PublicId = Guid.Parse("5c0d8a4e-8f1b-4d63-9c1e-7a2b3c4d5e6f");

    [TestMethod]
    public void TheAssistantsSummaryAndOpenQuestionsShowUnderWrittenByTheAssistantAsText()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: true, new WrittenByAssistant("Adds <i>the owner</i> tag.", ["Which <a href=x>team</a>?", "Keep the SKU?"])));
        using var context = CreateContext();

        var panel = Render(context);

        var written = panel.WaitForElement($"[data-testid={TestIds.ChatDraftWritten}]");
        Assert.AreEqual(
            "Written by the assistant|Adds <i>the owner</i> tag.|Which <a href=x>team</a>?|Keep the SKU?",
            string.Join('|', written.Children.SelectMany(c => c.TagName == "UL" ? c.Children.AsEnumerable() : [c]).Select(e => e.TextContent.Trim())));
        Assert.IsEmpty(written.QuerySelectorAll("i, a"), "Model-authored text is never markup.");
    }

    [TestMethod]
    public void WhileTheAssistantAnswersSaveDraftAndConfirmAreDisabledAndThePanelSaysWhy()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: false) with { TurnActive = true });
        using var context = CreateContext();

        var panel = Render(context);

        var confirm = panel.WaitForElement($"[data-testid={TestIds.ChatDraftConfirm}]");
        Assert.AreEqual(
            "True|True|Wait for the assistant to finish, then save.",
            $"{confirm.HasAttribute("disabled")}|{panel.Find($"[data-testid={TestIds.ChatDraftSave}]").HasAttribute("disabled")}|{panel.Find($"[data-testid={TestIds.ChatDraftTurnActive}]").TextContent.Trim()}");
    }

    [TestMethod]
    public void WhileTheAICheckRunsThePanelSaysTheCheckIsRunningNotThatTheAssistantAnswers()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: true) with { TurnActive = true, ReviewRunning = true });
        using var context = CreateContext();

        var panel = Render(context);

        var save = panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]");
        Assert.AreEqual(
            "True|The AI check is still running. Wait for it to finish.|0",
            $"{save.HasAttribute("disabled")}|{panel.Find($"[data-testid={TestIds.ChatDraftReviewRunning}]").TextContent.Trim()}|{panel.FindAll($"[data-testid={TestIds.ChatDraftTurnActive}]").Count}");
    }

    [TestMethod]
    public void BeforeTheFirstProposalThePanelSaysTheProposalBuildsAsThePersonAnswers()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(new ChatDraftPanelDto(ConversationId, new DraftGetResult(0, null, null)));
        using var context = CreateContext();

        var panel = Render(context);

        Assert.AreEqual("The proposal builds here as you answer.", panel.WaitForElement($"[data-testid={TestIds.ChatDraftEmpty}]").TextContent.Trim());
        Assert.IsEmpty(panel.FindAll($"[data-testid={TestIds.ChatDraftSave}]"));
    }

    [TestMethod]
    public void TheDraftShowsEachValueAsTextWithWhereItCameFromAndSaveWaitsForEveryTargetToBeConfirmed()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: false));
        using var context = CreateContext();

        var panel = Render(context);

        var values = panel.WaitForElements($"[data-testid={TestIds.ChatDraftParameter}]");
        Assert.AreEqual(
            "owner = <b>team-payments</b> · filled by the assistant · matches Azure text|accountName = stbilling01 · you wrote this",
            string.Join('|', values.Select(v => v.TextContent.Trim())));
        Assert.IsEmpty(panel.Find($"[data-testid={TestIds.ChatDraftPanel}]").QuerySelectorAll("b"), "A value is text, never markup.");
        Assert.Contains("stbilling01", panel.Find($"[data-testid={TestIds.ChatDraftTarget}]").TextContent);
        Assert.HasCount(1, panel.FindAll($"[data-testid={TestIds.ChatDraftConfirm}]"));
        Assert.IsTrue(panel.Find($"[data-testid={TestIds.ChatDraftSave}]").HasAttribute("disabled"), "A draft is saved once the person confirmed every target.");
    }

    [TestMethod]
    public void ConfirmThisResourceSendsTheShownDraftVersionAndReadsTheDraftAgain()
    {
        var reads = 0;
        Runner.AnswerWith<ChatDraftViews, ChatDraftPanelDto>(() => Task.FromResult(Draft(confirmed: Interlocked.Increment(ref reads) > 1)));
        Runner.Complete<ChatDraftViews>();
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftConfirm}]").Click();

        panel.WaitForAssertion(() => Assert.IsEmpty(panel.FindAll($"[data-testid={TestIds.ChatDraftConfirm}]")));
        var command = Runner.CommandsRunOn<ChatDraftViews>().SelectMany(c => c.Captured).OfType<ConfirmDraftTargetCommand>().Single();
        Assert.AreEqual($"{PublicId}|{DraftVersion}|{ResourceRef}", $"{command.ConversationPublicId}|{command.DraftVersion}|{command.ResourceRef}");
        Assert.IsFalse(panel.Find($"[data-testid={TestIds.ChatDraftSave}]").HasAttribute("disabled"));
    }

    [TestMethod]
    public void SaveDraftSavesTheShownVersionAndLinksToTheRequestItBecame()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: true));
        Runner.Answer<ChatDraftViews, int>(1042);
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]").Click();

        var saved = panel.WaitForElement($"[data-testid={TestIds.ChatDraftSaved}]");
        Assert.AreEqual("/requests/1042", saved.QuerySelector("a")?.GetAttribute("href"));
        var save = Assert.ContainsSingle(Runner.CallsTo<ChatDraftViews, int>());
        var command = save.Captured.OfType<SaveDraftCommand>().Single();
        Assert.AreEqual($"{PublicId}|{DraftVersion}", $"{command.ConversationPublicId}|{command.DraftVersion}");
    }

    [TestMethod]
    public void SaveDraftSaysWhichVersionItSavedAndThatItsPreviewWasQueued()
    {
        var reads = 0;
        Runner.AnswerWith<ChatDraftViews, ChatDraftPanelDto>(() => Task.FromResult(Interlocked.Increment(ref reads) > 1 ? SavedAs(1042, requestVersion: 2) : Draft(confirmed: true)));
        Runner.Answer<ChatDraftViews, int>(1042);
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]").Click();

        panel.WaitForAssertion(() => Assert.AreEqual(
            "Saved as v2 and its preview was queued; open the request to follow it.",
            panel.Find($"[data-testid={TestIds.ChatDraftSaved}]").TextContent.Trim()));
        Assert.AreEqual("/requests/1042", panel.Find($"[data-testid={TestIds.ChatDraftSaved}] a").GetAttribute("href"));
    }

    [TestMethod]
    public void SavingADraftAlreadySavedAgainNamesTheVersionItWasSavedAs()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(SavedAs(1042, requestVersion: 2));
        Runner.Answer<ChatDraftViews, int>(1042);
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]").Click();

        panel.WaitForAssertion(() => Assert.AreEqual(
            "Saved as v2 and its preview was queued; open the request to follow it.",
            panel.Find($"[data-testid={TestIds.ChatDraftSaved}]").TextContent.Trim()));
        var save = Assert.ContainsSingle(Runner.CallsTo<ChatDraftViews, int>());
        Assert.AreEqual(DraftVersion, save.Captured.OfType<SaveDraftCommand>().Single().DraftVersion);
    }

    [TestMethod]
    public void ASaveWhoseRereadShowsAnotherDraftVersionSavedNamesNoVersion()
    {
        var reads = 0;
        Runner.AnswerWith<ChatDraftViews, ChatDraftPanelDto>(() => Task.FromResult(Interlocked.Increment(ref reads) > 1 ? SavedAs(1042, requestVersion: 3, savedDraftVersion: DraftVersion + 1) : Draft(confirmed: true)));
        Runner.Answer<ChatDraftViews, int>(1042);
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]").Click();

        panel.WaitForAssertion(() => Assert.AreEqual(
            "Saved and its preview was queued; open the request to follow it.",
            panel.Find($"[data-testid={TestIds.ChatDraftSaved}]").TextContent.Trim()));
    }

    [TestMethod]
    public void ASaveOnADraftThatChangedInAnotherTabSaysSo()
    {
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(Draft(confirmed: true));
        Runner.Fail<ChatDraftViews, int>(new DomainException(DraftErrorCodes.VersionConflict, DomainErrorKind.Conflict, "changed"));
        using var context = CreateContext();
        var panel = Render(context);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftSave}]").Click();

        Assert.AreEqual(
            "The draft changed in another tab. Reload to see the latest version.",
            panel.WaitForElement($"[data-testid={TestIds.ChatDraftError}]").TextContent.Trim());
        Assert.IsEmpty(panel.FindAll($"[data-testid={TestIds.ChatDraftSaved}]"));
    }

    [TestMethod]
    public async Task AProposalPublishedOnTheConversationIsReadAgainAndThePanelStopsListeningWhenItCloses()
    {
        var reads = 0;
        Runner.AnswerWith<ChatDraftViews, ChatDraftPanelDto>(() => Task.FromResult(Interlocked.Increment(ref reads) == 1
            ? new ChatDraftPanelDto(ConversationId, new DraftGetResult(0, null, null))
            : Draft(confirmed: false)));
        var context = CreateContext();
        var panel = Render(context);
        panel.WaitForElement($"[data-testid={TestIds.ChatDraftEmpty}]");

        ChatEvents.Publish(ConversationId);

        panel.WaitForElement($"[data-testid={TestIds.ChatDraftConfirm}]");
        var whileOpen = ChatEvents.SubscriberCount;
        await context.DisposeAsync();
        Assert.AreEqual("1|0", $"{whileOpen}|{ChatEvents.SubscriberCount}");
    }

    private static IRenderedComponent<ChatDraftPanel> Render(BunitContext context) =>
        context.Render<ChatDraftPanel>(p => p.Add(c => c.ConversationPublicId, PublicId));

    private static ChatDraftPanelDto SavedAs(int requestId, int requestVersion, int savedDraftVersion = DraftVersion)
    {
        var draft = Draft(confirmed: true);
        return draft with { Draft = draft.Draft with { Request = new DraftRequestState(requestId, requestVersion, null, savedDraftVersion, requestVersion) } };
    }

    private static ChatDraftPanelDto Draft(bool confirmed, WrittenByAssistant? written = null) => new(
        ConversationId,
        new DraftGetResult(
            DraftVersion,
            new DraftState(
                "storage-account",
                1,
                "billing",
                "test",
                IsProduction: false,
                [new DraftParameterState("owner", "<b>team-payments</b>", "assistant", MatchesAzureText: true), new DraftParameterState("accountName", "stbilling01", "named_by_requester", false)],
                [new DraftTargetState(ResourceRef, "stbilling01", "Microsoft.Storage/storageAccounts", confirmed, confirmed ? DraftVersion : null)],
                written ?? new WrittenByAssistant("Adds the owner tag.", []),
                DraftFindings.NotSaved),
            null));
}
