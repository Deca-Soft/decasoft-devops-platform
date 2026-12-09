using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.UnitTests.Security;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class ConversationReadTests
{
    // FakeCurrentUser is user 1.
    private const int Reader = 1;
    private const int SomeoneElse = 2;

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public async Task TheOwnerReadsTheirConversationAndItsMessagesInOrder(string role)
    {
        var store = new FakeConversationStore();
        var conversation = Conversation.Start(Guid.NewGuid(), Reader, Now);
        var id = store.Add(conversation);
        store.AddMessage(id, Message(id, 2, "second"));
        store.AddMessage(id, Message(id, 1, "first"));

        var read = await Reads(store, role).GetAsync(conversation.PublicId, afterSequence: 0, TestContext.CancellationToken);

        Assert.AreEqual(conversation.PublicId, read.PublicId);
        Assert.AreEqual("1,2", string.Join(',', read.Messages.Select(m => m.Sequence)));
        Assert.IsFalse(read.MoreMessages);
    }

    [TestMethod]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public async Task AnotherPersonsConversationReadsExactlyAsOneThatDoesNotExist(string role)
    {
        var store = new FakeConversationStore();
        var others = Conversation.Start(Guid.NewGuid(), SomeoneElse, Now);
        var id = store.Add(others);
        store.AddMessage(id, Message(id, 1, "private"));
        var reads = Reads(store, role);

        var hidden = await Assert.ThrowsExactlyAsync<DomainException>(() => reads.GetAsync(others.PublicId, 0, TestContext.CancellationToken));
        var missing = await Assert.ThrowsExactlyAsync<DomainException>(() => reads.GetAsync(Guid.NewGuid(), 0, TestContext.CancellationToken));

        Assert.AreEqual($"{missing.Code}|{missing.Kind}|{missing.Message}", $"{hidden.Code}|{hidden.Kind}|{hidden.Message}");
        Assert.AreEqual($"{ConversationErrorCodes.NotFound}|{DomainErrorKind.NotFound}", $"{hidden.Code}|{hidden.Kind}");
    }

    [TestMethod]
    public async Task AViewerCannotReadAConversationEvenTheirOwn()
    {
        var store = new FakeConversationStore();
        var own = Conversation.Start(Guid.NewGuid(), Reader, Now);
        store.Add(own);

        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => Reads(store, AppRoles.Viewer).GetAsync(own.PublicId, 0, TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.Forbidden, refused.Code);
    }

    [TestMethod]
    public async Task AReadListsAtMostItsCapAndSaysMoreFollow()
    {
        var store = new FakeConversationStore();
        var conversation = Conversation.Start(Guid.NewGuid(), Reader, Now);
        var id = store.Add(conversation);
        for (var sequence = 1; sequence <= ConversationMessage.ReadMaxCount + 5; sequence++)
        {
            store.AddMessage(id, Message(id, sequence, "m"));
        }

        var first = await Reads(store, AppRoles.Requester).GetAsync(conversation.PublicId, 0, TestContext.CancellationToken);
        var rest = await Reads(store, AppRoles.Requester).GetAsync(conversation.PublicId, first.Messages[^1].Sequence, TestContext.CancellationToken);

        Assert.AreEqual($"{ConversationMessage.ReadMaxCount}|True", $"{first.Messages.Count}|{first.MoreMessages}");
        Assert.AreEqual($"5|False|{ConversationMessage.ReadMaxCount + 1}", $"{rest.Messages.Count}|{rest.MoreMessages}|{rest.Messages[0].Sequence}");
    }

    [TestMethod]
    public async Task AReadStopsAtItsContentLimitAndSaysMoreFollow()
    {
        const int Budget = ConversationMessage.ReadMaxContentLength;
        var store = new FakeConversationStore();
        var conversation = Conversation.Start(Guid.NewGuid(), Reader, Now);
        var id = store.Add(conversation);
        store.AddMessage(id, Message(id, 1, "small"));
        for (var sequence = 2; sequence <= 4; sequence++)
        {
            store.AddMessage(id, Message(id, sequence, new string('x', (Budget / 2) + 1)));
        }

        var reads = Reads(store, AppRoles.Requester);
        var pages = new List<ConversationDto> { await reads.GetAsync(conversation.PublicId, 0, TestContext.CancellationToken) };
        while (pages[^1].MoreMessages)
        {
            pages.Add(await reads.GetAsync(conversation.PublicId, pages[^1].Messages[^1].Sequence, TestContext.CancellationToken));
        }

        Assert.AreEqual("1,2|3|4", string.Join('|', pages.Select(p => string.Join(',', p.Messages.Select(m => m.Sequence)))));
        Assert.IsTrue(pages.All(p => p.Messages.Sum(m => m.ContentJson.Length) <= Budget), "No page holds more content than its limit.");
    }

    [TestMethod]
    public async Task TheChatStateNamesTheLatestTurnWithHowItEnded()
    {
        var store = new FakeConversationStore();
        var conversation = Conversation.Start(Guid.NewGuid(), Reader, Now);
        var id = store.Add(conversation);
        store.Turns.Add(Turn(id, Now.AddMinutes(-2), 1));
        store.Turns.Add(Turn(id, Now.AddMinutes(-1), 2));
        store.Turns.Add(Turn(store.Add(Conversation.Start(Guid.NewGuid(), Reader, Now)), Now, 3));

        var state = await Reads(store, AppRoles.Requester).GetChatStateAsync(conversation.PublicId, TestContext.CancellationToken);

        Assert.AreEqual(
            $"{id}|{ConversationStatus.Open}|2|{AgentTurnStatus.Queued}|False",
            $"{state.ConversationId}|{state.Status}|{state.LatestTurn?.TurnId}|{state.LatestTurn?.Status}|{state.LatestTurn?.CancelRequested}");
    }

    [TestMethod]
    public async Task AnotherPersonsChatStateReadsExactlyAsOneThatDoesNotExist()
    {
        var store = new FakeConversationStore();
        var others = Conversation.Start(Guid.NewGuid(), SomeoneElse, Now);
        store.Turns.Add(Turn(store.Add(others), Now, 1));
        var reads = Reads(store, AppRoles.Requester);

        var hidden = await Assert.ThrowsExactlyAsync<DomainException>(() => reads.GetChatStateAsync(others.PublicId, TestContext.CancellationToken));
        var missing = await Assert.ThrowsExactlyAsync<DomainException>(() => reads.GetChatStateAsync(Guid.NewGuid(), TestContext.CancellationToken));

        Assert.AreEqual($"{missing.Code}|{missing.Kind}|{missing.Message}", $"{hidden.Code}|{hidden.Kind}|{hidden.Message}");
    }

    [TestMethod]
    public void NoActionLetsAnyoneReadAnotherPersonsConversation()
    {
        var conversationActions = Enum.GetValues<AppAction>().Where(a => a.ToString().Contains("Conversation", StringComparison.Ordinal)).ToArray();

        Assert.AreEqual(nameof(AppAction.ReadOwnConversations), string.Join(',', conversationActions));
    }

    private static ConversationReads Reads(FakeConversationStore store, string role)
    {
        var user = new FakeCurrentUser(role);
        return new ConversationReads(store, new RoleAuthorizer(user), user);
    }

    private static AgentTurn Turn(int conversationId, DateTimeOffset queuedAt, int id)
    {
        var turn = AgentTurn.QueueChat(Guid.NewGuid(), conversationId, queuedAt.AddMinutes(5), queuedAt, DevOpsPlatform.Domain.Users.UserRoles.Requester, queuedAt);
        typeof(AgentTurn).GetProperty(nameof(AgentTurn.Id))!.SetValue(turn, id);
        return turn;
    }

    private static ConversationMessage Message(int conversationId, int sequence, string text) =>
        ConversationMessage.Record(Guid.NewGuid(), conversationId, sequence, MessageRole.User, MessageOrigin.UserTyped, $"[{{\"type\":\"text\",\"text\":\"{text}\"}}]", inContext: true, Now);
}
