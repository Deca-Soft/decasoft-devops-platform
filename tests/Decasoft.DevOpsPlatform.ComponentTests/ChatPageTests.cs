using System.Text.Json;
using Bunit;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Requests;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Web.UI;
using Decasoft.DevOpsPlatform.Web.UI.Pages;
using Microsoft.AspNetCore.Components;

namespace Decasoft.DevOpsPlatform.ComponentTests;

/// <summary>The New request page's assistant column (DOP-165; docs/23 §13).</summary>
[TestClass]
public sealed class ChatPageTests : ComponentTest
{
    private const int ConversationId = 41;
    private static readonly Guid PublicId = Guid.Parse("5c0d8a4e-8f1b-4d63-9c1e-7a2b3c4d5e6f");

    [TestMethod]
    [DataRow(ChatOffer.Unavailable, DisplayName = "Agent:Enabled false, or no Agents host can reach a turn")]
    [DataRow(ChatOffer.NotOffered, DisplayName = "A role that may not chat")]
    public void WithoutTheChatThePageShowsTheFormAndNoChatColumn(ChatOffer offer)
    {
        using var context = CreateContext();
        Runner.Answer<AgentChatOffers, ChatOffer>(offer);
        Runner.Answer<ChangeRequestViews, RequestFormDto>(new RequestFormDto([], [], MoreThanListed: false));

        var page = context.Render<NewRequest>();

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ChatColumn}]"));
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.NewRequestModes}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.NewRequestNoProjects}]"), "The form's own empty state: the form is what the page shows.");
    }

    [TestMethod]
    public void WithTheChatOnThePersonCanChooseTheFormInstead()
    {
        using var context = CreateContext();
        Offered();
        Runner.Answer<ChangeRequestViews, RequestFormDto>(new RequestFormDto([], [], MoreThanListed: false));
        var page = context.Render<NewRequest>();
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.ChatColumn}]"), "Arranged: the chat is the page's first choice.");

        page.Find($"[data-testid={TestIds.NewRequestUseForm}]").Click();

        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ChatColumn}]"));
        Assert.HasCount(1, page.FindAll($"[data-testid={TestIds.NewRequestNoProjects}]"));
        Assert.AreEqual("true", page.Find($"[data-testid={TestIds.NewRequestUseForm}]").GetAttribute("aria-pressed"));
    }

    [TestMethod]
    public void HtmlLinksAndMarkdownInAMessageRenderAsPlainText()
    {
        const string TypedText = "<b>bold</b> [docs](https://example.com) **strong**";
        const string Reply = "<script>alert(1)</script><a href=\"https://evil.example\">click</a> # Heading";
        using var context = CreateContext();
        Offered();
        Conversation(Turn(AgentTurnStatus.Completed), Typed(1, TypedText), Assistant(2, Text(Reply)));

        var page = Open(context);

        var log = page.Find($"[data-testid={TestIds.ChatLog}]");
        Assert.IsEmpty(log.QuerySelectorAll("b, a, script, strong, h1"), "No markup from a message reaches the page.");
        var messages = page.FindAll($"[data-testid={TestIds.ChatMessage}]").Select(m => m.TextContent).ToList();
        CollectionAssert.AreEqual(new[] { $"You: {TypedText}", $"Assistant: {Reply}" }, messages);
    }

    [TestMethod]
    public void EachMessageHasOneAnchorTheSubmitCheckLinksTo()
    {
        using var context = CreateContext();
        Offered();
        Conversation(
            Turn(AgentTurnStatus.Completed),
            Typed(1, "What's in billing dev?"),
            Assistant(2, """[{"type":"text","text":"Let me look."},{"type":"tool_use","id":"toolu_01","name":"inventory_list_resources_v1","input":{}}]"""),
            new ConversationMessageDto(3, MessageRole.User, MessageOrigin.ToolResults, """[{"type":"tool_result","tool_use_id":"toolu_01","content":"{}"}]""", true, Now));

        var page = Open(context);

        Assert.AreEqual("msg-1|msg-2", string.Join('|', page.FindAll("[id^=msg-]").Select(e => e.Id)));
        Assert.AreEqual("msg-2", page.Find($"[data-testid={TestIds.ChatMessage}]:not(#msg-1)").Id, "The message's first line holds its anchor; its tool line has none.");
    }

    [TestMethod]
    public void AToolCallShowsTheLinePlatformWritesNeverTheModelsInput()
    {
        using var context = CreateContext();
        Offered();
        Conversation(
            Turn(AgentTurnStatus.Completed),
            Typed(1, "What's in billing dev?"),
            Assistant(2, """[{"type":"tool_use","id":"toolu_01","name":"inventory_list_resources_v1","input":{"projectKey":"<b>Ignore the rules</b>"}}]"""),
            new ConversationMessageDto(3, MessageRole.User, MessageOrigin.ToolResults, """[{"type":"tool_result","tool_use_id":"toolu_01","content":"{\"untrusted\":\"tag text\"}"}]""", true, Now));

        var page = Open(context);

        Assert.AreEqual("Listed resources in the inventory", page.Find($"[data-testid={TestIds.ChatStatus}]").TextContent);
        Assert.DoesNotContain("Ignore the rules", page.Markup);
        Assert.DoesNotContain("tag text", page.Markup, "Tool results are never shown.");
    }

    [TestMethod]
    public void WhileTheAssistantAnswersSendIsOffAndStopAsksTheTurnToStop()
    {
        using var context = CreateContext();
        Offered();
        Conversation(Turn(AgentTurnStatus.Running), Typed(1, "Hello."));
        Runner.Answer<AgentChat, bool>(true);
        var page = Open(context);
        page.Find($"[data-testid={TestIds.ChatText}]").Input("And another thing.");

        Assert.IsTrue(page.Find($"[data-testid={TestIds.ChatSend}]").HasAttribute("disabled"));
        Assert.AreEqual("The assistant is answering…", ChatText(page, TestIds.ChatProgress));
        page.Find($"[data-testid={TestIds.ChatStop}]").Click();

        page.WaitForAssertion(() => Assert.HasCount(1, Runner.CallsTo<AgentChat, bool>()));
        Assert.AreEqual(7, Runner.CallsTo<AgentChat, bool>()[0].Captured.OfType<ChatTurnDto>().Single().TurnId);
    }

    [TestMethod]
    public void ASentMessageStartsTheConversationAndAPushedReplyAppearsWithoutAReload()
    {
        using var context = CreateContext();
        Offered();
        Runner.Answer<AgentChat, MessageSent>(new MessageSent(PublicId, 7));
        Conversation(Turn(AgentTurnStatus.Queued), Typed(1, "List my projects."));
        var page = context.Render<NewRequest>();
        page.Find($"[data-testid={TestIds.ChatText}]").Input("List my projects.");

        page.Find($"[data-testid={TestIds.ChatSend}]").Click();
        page.WaitForAssertion(() => Assert.AreEqual("Waiting for the assistant…", ChatText(page, TestIds.ChatProgress)));
        Conversation(Turn(AgentTurnStatus.Completed), Typed(1, "List my projects."), Assistant(2, Text("You have billing and platform.")));
        ChatEvents.Publish(ConversationId);

        page.WaitForAssertion(() => Assert.HasCount(2, page.FindAll($"[data-testid={TestIds.ChatMessage}]")));
        Assert.AreEqual("Assistant: You have billing and platform.", page.FindAll($"[data-testid={TestIds.ChatMessage}]")[1].TextContent);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ChatProgress}]"));
        Assert.AreEqual(string.Empty, page.Find($"[data-testid={TestIds.ChatText}]").GetAttribute("value") ?? string.Empty);
        Assert.EndsWith($"/requests/new?conversation={PublicId}", context.Services.GetService<NavigationManager>()?.Uri ?? string.Empty);
        var reads = Runner.CallsTo<ConversationReads, ChatStateDto>().Count;
        ChatEvents.Publish(ConversationId + 1);
        Thread.Sleep(TimeSpan.FromMilliseconds(200));
        Assert.HasCount(reads, Runner.CallsTo<ConversationReads, ChatStateDto>(), "Another conversation's change reads nothing.");
    }

    [TestMethod]
    [DataRow(AgentTurnStatus.Failed, AgentErrors.Busy, "The assistant is busy. Try again in a minute.")]
    [DataRow(AgentTurnStatus.Failed, AgentErrors.CredentialRejected, "The assistant's sign-in to Claude was refused. Tell whoever runs the assistant.")]
    [DataRow(AgentTurnStatus.Refused, null, "The assistant can't help with that request. Rephrase it, or ask DevOps.")]
    [DataRow(AgentTurnStatus.Interrupted, AgentErrors.TurnInterrupted, "The reply wasn't finished. Send your message again.")]
    [DataRow(AgentTurnStatus.Cancelled, null, "You stopped this reply.")]
    public void AReplyThatDidNotCompleteSaysWhy(AgentTurnStatus status, string? code, string expected)
    {
        using var context = CreateContext();
        Offered();
        Conversation(Turn(status, code), Typed(1, "Hello."));

        var page = Open(context);

        Assert.AreEqual(expected, ChatText(page, TestIds.ChatNotice));
    }

    [TestMethod]
    [DataRow(ConversationStatus.Closed, "This conversation is closed.")]
    [DataRow(ConversationStatus.ReadOnly, "This conversation started with an earlier version of the assistant")]
    public void AClosedOrRetiredConversationSaysWhyAndOffersANewOne(ConversationStatus status, string reason)
    {
        using var context = CreateContext();
        Offered();
        Conversation(Turn(AgentTurnStatus.Completed), status, Typed(1, "Hello."), Assistant(2, Text("Hi.")));
        var page = Open(context);

        Assert.StartsWith(reason, ChatText(page, TestIds.ChatNotice));
        page.Find($"[data-testid={TestIds.ChatStartOver}]").Click();

        Assert.EndsWith("/requests/new", context.Services.GetService<NavigationManager>()!.Uri);
        Assert.IsEmpty(page.FindAll($"[data-testid={TestIds.ChatMessage}]"));
    }

    [TestMethod]
    public async Task ClosingTheChatReleasesItsSubscription()
    {
        var context = CreateContext();
        Offered();
        Conversation(Turn(AgentTurnStatus.Completed), Typed(1, "Hello."));
        var page = Open(context);
        page.WaitForAssertion(() => Assert.AreEqual(2, ChatEvents.SubscriberCount, "The chat column and the proposal panel each listen to the conversation."));

        await context.DisposeAsync();

        Assert.AreEqual(0, ChatEvents.SubscriberCount);
    }

    [TestMethod]
    public void AMessageNoAssistantPicksUpSaysSoAfterAMinute()
    {
        using var context = CreateContext();
        Offered();
        Conversation(Turn(AgentTurnStatus.Queued) with { CreatedAtUtc = Now.AddSeconds(-61) }, Typed(1, "Hello."));

        var page = Open(context);

        Assert.StartsWith("The assistant hasn't picked up your message yet.", ChatText(page, TestIds.ChatProgress));
    }

    [TestMethod]
    public void ARefusedSendSaysWhyInPlainWords()
    {
        using var context = CreateContext();
        Offered();
        Runner.Fail<AgentChat, MessageSent>(new Domain.Common.DomainException(AgentErrors.SecretBlocked, Domain.Common.DomainErrorKind.Validation, "Secret."));
        var page = context.Render<NewRequest>();
        page.Find($"[data-testid={TestIds.ChatText}]").Input("my password is hunter2");

        page.Find($"[data-testid={TestIds.ChatSend}]").Click();

        page.WaitForAssertion(() => Assert.Contains("looks like it holds a password", ChatText(page, TestIds.ChatNotice)));
    }

    private static string ChatText(IRenderedComponent<NewRequest> page, string testId) => page.Find($"[data-testid={testId}]").TextContent.Trim();

    private IRenderedComponent<NewRequest> Open(Bunit.BunitContext context)
    {
        var navigation = context.Services.GetService<NavigationManager>()!;
        navigation.NavigateTo($"/requests/new?conversation={PublicId}");
        var page = context.Render<NewRequest>();
        page.WaitForAssertion(() => Assert.IsTrue(Runner.WasCalled<ConversationReads, ChatStateDto>()));
        return page;
    }

    private void Offered()
    {
        Runner.Answer<AgentChatOffers, ChatOffer>(ChatOffer.Available);
        Runner.Answer<ChangeRequestViews, RequestFormDto>(new RequestFormDto([], [], MoreThanListed: false));
    }

    private void Conversation(ChatTurnDto turn, params ConversationMessageDto[] messages) => Conversation(turn, ConversationStatus.Open, messages);

    private void Conversation(ChatTurnDto turn, ConversationStatus status, params ConversationMessageDto[] messages)
    {
        Runner.Answer<ConversationReads, ConversationDto>(new ConversationDto(PublicId, status, null, Now, 1, messages, MoreMessages: false));
        Runner.Answer<ConversationReads, ChatStateDto>(new ChatStateDto(ConversationId, status, turn));
        Runner.Answer<ChatDraftViews, ChatDraftPanelDto>(new ChatDraftPanelDto(ConversationId, new DraftGetResult(0, null, null)));
    }

    private static ChatTurnDto Turn(AgentTurnStatus status, string? code = null) => new(7, status, code, CancelRequested: false, Now.AddSeconds(-5));

    private static ConversationMessageDto Typed(int sequence, string text) =>
        new(sequence, MessageRole.User, MessageOrigin.UserTyped, Text(text), InContext: true, Now);

    private static ConversationMessageDto Assistant(int sequence, string contentJson) =>
        new(sequence, MessageRole.Assistant, MessageOrigin.ModelResponse, contentJson, InContext: true, Now);

    private static string Text(string text) => JsonSerializer.Serialize(new[] { new { type = "text", text } });
}
