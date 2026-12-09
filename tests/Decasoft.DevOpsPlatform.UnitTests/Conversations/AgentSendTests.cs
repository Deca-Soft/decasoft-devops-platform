using Decasoft.DevOpsPlatform.Application.Conversations;
using Microsoft.Extensions.Logging.Abstractions;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Requests;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class AgentSendTests
{
    private const int Owner = 7;
    private const int SomeoneElse = 8;
    private const string Retired = "1111111111111111111111111111111111111111111111111111111111111111";

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly string Canary = FakeSecrets.Canary("agent-send");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheFirstSendStartsTheConversationWithTheMessageAndAQueuedTurn()
    {
        var store = new FakeConversationStore();

        var sent = await Chat(store).SendAsync(new SendMessage(null, Guid.NewGuid(), "List my projects."), TestContext.CancellationToken);

        var conversation = Assert.ContainsSingle(store.Conversations);
        var message = Assert.ContainsSingle(store.Messages);
        var turn = Assert.ContainsSingle(store.Turns);
        Assert.AreEqual($"{conversation.PublicId}|{Owner}|{ConversationStatus.Open}", $"{sent.ConversationPublicId}|{conversation.OwnerUserId}|{conversation.Status}");
        Assert.AreEqual($"1|{MessageRole.User}|{MessageOrigin.UserTyped}|True", $"{message.Sequence}|{message.Role}|{message.Origin}|{message.InContext}");
        Assert.AreEqual("""[{"type":"text","text":"List my projects."}]""", message.ContentJson);
        Assert.AreEqual($"{turn.Id}|{AgentTurnKind.Chat}|{AgentTurnStatus.Queued}", $"{sent.TurnId}|{turn.Kind}|{turn.Status}");
    }

    [TestMethod]
    public async Task TheSameSendRepeatedAnswersTheSameAndStoresNothingMore()
    {
        var store = new FakeConversationStore();
        var command = new SendMessage(null, Guid.NewGuid(), "List my projects.");
        var chat = Chat(store);

        var first = await chat.SendAsync(command, TestContext.CancellationToken);
        var again = await chat.SendAsync(command, TestContext.CancellationToken);

        Assert.AreEqual(first, again);
        Assert.AreEqual("1|1|1", $"{store.ConversationCount}|{store.Messages.Count()}|{store.Turns.Count}");
    }

    [TestMethod]
    public async Task TheTurnKeepsTheRolesTheSendActedWithAndTheSessionItWasSentFromAndWakesWaitingClaims()
    {
        var store = new FakeConversationStore();
        var signal = new AgentTurnSignal();
        var waiting = signal.Next;
        var user = new SessionUser(Owner, Now.AddHours(-2), AppRoles.Requester, AppRoles.Viewer);

        await Chat(store, user: user, signal: signal).SendAsync(new SendMessage(null, Guid.NewGuid(), "Hello."), TestContext.CancellationToken);

        var turn = Assert.ContainsSingle(store.Turns);
        Assert.AreEqual($"{UserRoles.Requester | UserRoles.Viewer}|{Now.AddHours(-2):O}", $"{turn.SenderRoles}|{turn.SenderSessionIssuedAtUtc:O}");
        Assert.IsTrue(waiting.IsCompleted, "A claim waiting in this process is woken.");
    }

    [TestMethod]
    public async Task TheTurnsDeadlineIsTheClockPlusTheConfiguredDeadline()
    {
        var store = new FakeConversationStore();
        var time = new FakeTimeProvider(Now);
        var limits = new AgentLimits { MessageDeadline = TimeSpan.FromSeconds(123) };

        await Chat(store, limits: limits, time: time).SendAsync(new SendMessage(null, Guid.NewGuid(), "Hello."), TestContext.CancellationToken);

        Assert.AreEqual(Now.AddSeconds(123), Assert.ContainsSingle(store.Turns).DeadlineUtc);
    }

    [TestMethod]
    public async Task AMessageAtTheCharacterLimitIsAcceptedAndOneCharacterMoreIsRefusedWithItsLedgerRow()
    {
        var store = new FakeConversationStore();
        var chat = Chat(store);

        await chat.SendAsync(new SendMessage(null, Guid.NewGuid(), new string('a', 4_000)), TestContext.CancellationToken);
        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => chat.SendAsync(new SendMessage(null, Guid.NewGuid(), new string('a', 4_001)), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.LimitRefused, error.Code);
        Assert.AreEqual("1|1", $"{store.Messages.Count()}|{store.Turns.Count}", "The refused message stored nothing.");
        var entry = Assert.ContainsSingle(store.Ledger);
        Assert.AreEqual($"{AgentAuditEntries.LimitRefusedAction}|{AgentErrors.MessageCharactersLimit}|{Owner}", $"{entry.Action}|{entry.OutcomeCode}|{entry.ActorUserId}");
    }

    [TestMethod]
    public async Task TheFortiethUserMessageIsAcceptedEvenAfterNoticesAndToolResults()
    {
        var store = new FakeConversationStore();
        var conversation = Seed(store, userMessages: 39, otherMessages: 6);

        var sent = await Chat(store).SendAsync(new SendMessage(conversation.PublicId, Guid.NewGuid(), "The 40th."), TestContext.CancellationToken);

        Assert.AreEqual(sent.TurnId, Assert.ContainsSingle(store.Turns).Id);
        Assert.AreEqual(46, store.Messages.Max(m => m.Sequence));
    }

    [TestMethod]
    public async Task TheFortyFirstUserMessageIsRefusedWithItsLedgerRowAndStoresNothing()
    {
        var store = new FakeConversationStore();
        var conversation = Seed(store, userMessages: 40, otherMessages: 0);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store).SendAsync(new SendMessage(conversation.PublicId, Guid.NewGuid(), "The 41st."), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.LimitRefused, error.Code);
        Assert.AreEqual("40|0", $"{store.Messages.Count()}|{store.Turns.Count}");
        var entry = Assert.ContainsSingle(store.Ledger);
        Assert.AreEqual($"{AgentAuditEntries.LimitRefusedAction}|{AgentErrors.UserMessagesLimit}|{store.IdOf(conversation)}", $"{entry.Action}|{entry.OutcomeCode}|{entry.ConversationId}");
    }

    [TestMethod]
    public async Task WithTheAgentTurnedOffSendIsRefusedAndNothingIsStored()
    {
        var store = new FakeConversationStore();
        var conversation = Seed(store, userMessages: 1, otherMessages: 0);
        var chat = Chat(store, limits: new AgentLimits { Enabled = false });

        var first = await Assert.ThrowsExactlyAsync<DomainException>(() => chat.SendAsync(new SendMessage(null, Guid.NewGuid(), "Hello."), TestContext.CancellationToken));
        var next = await Assert.ThrowsExactlyAsync<DomainException>(() => chat.SendAsync(new SendMessage(conversation.PublicId, Guid.NewGuid(), $"Use {Canary}."), TestContext.CancellationToken));

        Assert.AreEqual($"{AgentErrors.Disabled}|{AgentErrors.Disabled}", $"{first.Code}|{next.Code}");
        Assert.AreEqual("1|1|0|0", $"{store.ConversationCount}|{store.Messages.Count()}|{store.Turns.Count}|{store.Ledger.Count}");
    }

    [TestMethod]
    public async Task SendToAConversationOfARetiredPromptVersionIsRefusedAndNothingIsStored()
    {
        var store = new FakeConversationStore();
        var conversation = Seed(store, userMessages: 1, otherMessages: 1, promptVersion: Retired);
        store.RetiredPromptVersions.Add(Retired);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store).SendAsync(new SendMessage(conversation.PublicId, Guid.NewGuid(), "Hello again."), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.PromptVersionRetired, error.Code);
        Assert.AreEqual("2|0|0", $"{store.Messages.Count()}|{store.Turns.Count}|{store.Ledger.Count}");
    }

    [TestMethod]
    public async Task AViewersSendIsForbidden()
    {
        var store = new FakeConversationStore();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store, role: AppRoles.Viewer).SendAsync(new SendMessage(null, Guid.NewGuid(), "Hello."), TestContext.CancellationToken));

        Assert.AreEqual($"{AuthErrorCodes.Forbidden}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual("0|0", $"{store.ConversationCount}|{store.Ledger.Count}");
    }

    [TestMethod]
    [DataRow(AppRoles.Requester)]
    [DataRow(AppRoles.Approver)]
    [DataRow(AppRoles.BackupApprover)]
    [DataRow(AppRoles.Admin)]
    public void ThePageOffersTheMessageBoxToEveryChatRole(string role)
    {
        Assert.IsTrue(Chat(new FakeConversationStore(), role: role).MayChat());
    }

    [TestMethod]
    public void AViewerMayNotOpenTheChatSoAskingWhetherTheMessageBoxIsOfferedIsForbidden()
    {
        var error = Assert.ThrowsExactly<DomainException>(() => Chat(new FakeConversationStore(), role: AppRoles.Viewer).MayChat());

        Assert.AreEqual(AuthErrorCodes.Forbidden, error.Code);
    }

    [TestMethod]
    public async Task SendToAnotherPersonsConversationAnswersAsNotFound()
    {
        var store = new FakeConversationStore();
        var others = Seed(store, userMessages: 1, otherMessages: 0, ownerUserId: SomeoneElse);

        var hidden = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store).SendAsync(new SendMessage(others.PublicId, Guid.NewGuid(), "Hello."), TestContext.CancellationToken));
        var missing = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store).SendAsync(new SendMessage(Guid.NewGuid(), Guid.NewGuid(), "Hello."), TestContext.CancellationToken));

        Assert.AreEqual($"{missing.Code}|{missing.Kind}|{missing.Message}", $"{hidden.Code}|{hidden.Kind}|{hidden.Message}");
        Assert.AreEqual(ConversationErrorCodes.NotFound, hidden.Code);
        Assert.AreEqual("1|0", $"{store.Messages.Count()}|{store.Turns.Count}");
    }

    [TestMethod]
    public async Task TextWithACanaryIsNotStoredAndTheLedgerRecordsTheBlockWithoutTheValue()
    {
        var store = new FakeConversationStore();
        var logger = new RecordingLogger<AgentMessageGate>();
        var chat = Chat(store, scanner: ScanAnswers.Scanner(ScanAnswers.Finishing, CanarySet.FromValues([Canary])), logger: logger);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            chat.SendAsync(new SendMessage(null, Guid.NewGuid(), $"The key is {Canary}, can you use it?"), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.SecretBlocked, error.Code);
        Assert.DoesNotContain(Canary, error.Message);
        Assert.AreEqual("0|0|0", $"{store.ConversationCount}|{store.Messages.Count()}|{store.Turns.Count}");
        var entry = Assert.ContainsSingle(store.Ledger);
        Assert.AreEqual($"{AgentAuditEntries.SecretBlockedAction}|{AgentMessageGate.UserTextWhere}|{Owner}", $"{entry.Action}|{entry.OutcomeCode}|{entry.ActorUserId}");
        Assert.Contains($"{(int)SecretKind.Canary}", entry.ChangeJson!);
        Assert.DoesNotContain(Canary, entry.ChangeJson!);
        var warning = Assert.ContainsSingle(logger.Entries);
        Assert.AreEqual(LogLevel.Warning, warning.Level);
        Assert.IsFalse(warning.State.Any(pair => $"{pair.Value}".Contains(Canary, StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow(ScanAnswers.OutOfTime, AgentErrors.MessageScanOutOfTime)]
    [DataRow(ScanAnswers.TooLong, AgentErrors.MessageScanTooLong)]
    public async Task AScanThatCouldNotFinishRefusesWithItsOwnCodeNeverTheSecretFoundOne(string answer, string expected)
    {
        var store = new FakeConversationStore();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store, scanner: ScanAnswers.Scanner(answer)).SendAsync(new SendMessage(null, Guid.NewGuid(), "Deploy a storage account for billing."), TestContext.CancellationToken));

        Assert.AreEqual(expected, error.Code);
        Assert.AreEqual("0|0|0", $"{store.ConversationCount}|{store.Messages.Count()}|{store.Ledger.Count}");
    }

    [TestMethod]
    public async Task ASecondSendWhileTheTurnIsQueuedIsRefusedWithTheAnotherTabMessage()
    {
        var store = new FakeConversationStore();
        var chat = Chat(store);
        var first = await chat.SendAsync(new SendMessage(null, Guid.NewGuid(), "First."), TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => chat.SendAsync(new SendMessage(first.ConversationPublicId, Guid.NewGuid(), "Second."), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.TurnActive, error.Code);
        Assert.AreEqual("The assistant is already answering in another tab. Wait for it to finish.", error.Message);
        Assert.AreEqual("1|1", $"{store.Messages.Count()}|{store.Turns.Count}");
    }

    [TestMethod]
    [DataRow(ConversationStatus.Closed, AgentErrors.ConversationClosed)]
    [DataRow(ConversationStatus.ReadOnly, AgentErrors.PromptVersionRetired)]
    public async Task AClosedOrReadOnlyConversationRefusesSend(ConversationStatus status, string expected)
    {
        var store = new FakeConversationStore();
        var conversation = Seed(store, userMessages: 1, otherMessages: 0);
        typeof(Conversation).GetProperty(nameof(Conversation.Status))!.SetValue(conversation, status);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            Chat(store).SendAsync(new SendMessage(conversation.PublicId, Guid.NewGuid(), "Hello."), TestContext.CancellationToken));

        Assert.AreEqual(expected, error.Code);
        Assert.AreEqual("1|0", $"{store.Messages.Count()}|{store.Turns.Count}");
    }

    private static Conversation Seed(FakeConversationStore store, int userMessages, int otherMessages, int ownerUserId = Owner, string? promptVersion = null)
    {
        var conversation = Conversation.Start(Guid.NewGuid(), ownerUserId, Now.AddMinutes(-30));
        if (promptVersion is not null)
        {
            typeof(Conversation).GetProperty(nameof(Conversation.PromptVersion))!.SetValue(conversation, promptVersion);
        }

        var id = store.Add(conversation);
        for (var sequence = 1; sequence <= userMessages + otherMessages; sequence++)
        {
            var origin = sequence <= userMessages ? MessageOrigin.UserTyped : (sequence % 2 == 0 ? MessageOrigin.Notice : MessageOrigin.ToolResults);
            store.AddMessage(id, ConversationMessage.Record(Guid.NewGuid(), id, sequence, MessageRole.User, origin, """[{"type":"text","text":"x"}]""", inContext: true, Now.AddMinutes(-20)));
        }

        return conversation;
    }

    internal static AgentChat Chat(
        FakeConversationStore store,
        string role = AppRoles.Requester,
        AgentLimits? limits = null,
        ISecretScanner? scanner = null,
        FakeTimeProvider? time = null,
        RecordingLogger<AgentMessageGate>? logger = null,
        ICurrentUser? user = null,
        AgentTurnSignal? signal = null)
    {
        user ??= new RequestUser(Owner, role);
        limits ??= new AgentLimits();
        var clock = time ?? new FakeTimeProvider(Now);
        var gate = new AgentMessageGate(scanner ?? ScanAnswers.Scanner(ScanAnswers.Finishing), store, store, user, limits, clock, logger ?? new RecordingLogger<AgentMessageGate>());
        var newTurn = new AgentNewTurnCheck(limits, store, signal ?? new AgentTurnSignal(), new AgentConversationNotifier(NullLogger<AgentConversationNotifier>.Instance), clock);
        return new AgentChat(store, new RoleAuthorizer(user), new TokenRoleGuard(user), user, newTurn, gate, new AgentSendStore(store, store, user, newTurn, limits, clock));
    }
}

internal sealed class SessionUser(int userId, DateTimeOffset sessionIssuedAtUtc, params string[] roles) : ICurrentUser
{
    public int UserId => userId;

    public Guid ObjectId { get; } = Guid.NewGuid();

    public IReadOnlyList<string> Roles => roles;

    public DateTimeOffset? SessionIssuedAtUtc => sessionIssuedAtUtc;
}
