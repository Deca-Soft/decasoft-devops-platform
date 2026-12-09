using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Send and Stop against real SQL: the transaction, the filtered unique index and the conditional UPDATE (docs/23 §6.2).
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class AgentChatPersistenceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly LostCommitAnswer _commits = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly TestCurrentUser _user = new();
    private ServiceProvider? _services;
    private int _owner;
    private AgentLimits _limits = new();

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable(TestSqlServer.EnabledVariable) != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence($"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}");
        services.ConfigureDbContext<PlatformDbContext>(options => options.AddInterceptors(_commits));
        services.AddSingleton<TimeProvider>(_time);
        services.AddScoped<ICurrentUser>(_ => _user);
        services.AddSingleton<IEntraDirectory>(new WebTests.EntitledEntraDirectory());
        services.AddSingleton(new EntraCheckSettings(Application: null));
        services.AddSingleton(_ => _limits);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        // A test database only: production migrations run from a script or bundle, never from code (docs/18).
        await InScopeAsync<PlatformDbContext>(db => db.Database.MigrateAsync(TestContext.CancellationToken));
        var objectId = Guid.NewGuid();
        _owner = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(objectId, [AppRoles.Requester], TestContext.CancellationToken));
        _user.UserId = _owner;
        _user.ObjectId = objectId;
        _user.Roles = [AppRoles.Requester];
        _user.SessionIssuedAtUtc = Now.AddHours(-1);
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_services is null)
        {
            return;
        }

        await InScopeAsync<PlatformDbContext>(db => db.Database.EnsureDeletedAsync());
        await _services.DisposeAsync();
    }

    [TestMethod]
    public async Task TheFirstSendLeavesOneConversationOneTypedMessageAndOneQueuedTurn()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "List my projects.");

        Assert.AreEqual($"{sent.ConversationPublicId}|{_owner}|{ConversationStatus.Open}", string.Join(',', await ConversationsAsync()));
        Assert.AreEqual($"1|{MessageOrigin.UserTyped}", string.Join(',', await MessagesAsync()));
        Assert.AreEqual($"{sent.TurnId}|{AgentTurnStatus.Queued}|{Now.AddSeconds(300):O}|False|0", string.Join(',', await TurnsAsync()));
    }

    [TestMethod]
    public async Task ASendWhoseCommitAnswerWasLostLeavesOneMessageAndOneTurn()
    {
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var sent = await SendAsync(null, key, "List my projects.");

        Assert.AreEqual(1, _commits.Lost);
        Assert.HasCount(1, await ConversationsAsync());
        Assert.AreEqual($"1|{MessageOrigin.UserTyped}", string.Join(',', await MessagesAsync()));
        Assert.AreEqual($"{sent.TurnId}", (await TurnsAsync()).Single().Split('|')[0]);
        Assert.AreEqual(sent, await SendAsync(null, key, "List my projects."), "Sent again by the page, it answers the same.");
    }

    [TestMethod]
    public async Task TwoSendsAtOnceLeaveOneMessageAndOneTurnAndTheOtherCallerIsToldAnotherTabIsAnswering()
    {
        var first = await SendAsync(null, Guid.NewGuid(), "First.");
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Completed}' WHERE [Id] = {first.TurnId}");
        MessageSent? other = null;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => InScopeAsync<IServiceProvider>(async services =>
        {
            var racing = new HookedConversations(services.GetRequiredService<IConversationRepository>())
            {
                AfterSendLoad = async () => other = await SendAsync(first.ConversationPublicId, Guid.NewGuid(), "From the other tab."),
            };
            var store = ActivatorUtilities.CreateInstance<AgentSendStore>(services, (IConversationRepository)racing);
            await ActivatorUtilities.CreateInstance<AgentChat>(services, (IConversationRepository)racing, store)
                .SendAsync(new SendMessage(first.ConversationPublicId, Guid.NewGuid(), "From this tab."), TestContext.CancellationToken);
        }));

        Assert.AreEqual(AgentErrors.TurnActive, error.Code);
        Assert.AreEqual("The assistant is already answering in another tab. Wait for it to finish.", error.Message);
        Assert.IsNotNull(other);
        Assert.AreEqual($"1|{MessageOrigin.UserTyped},2|{MessageOrigin.UserTyped}", string.Join(',', await MessagesAsync()));
        Assert.AreEqual($"{other.TurnId}|{AgentTurnStatus.Queued}", string.Join(',', (await TurnsAsync()).Where(t => t.Contains(nameof(AgentTurnStatus.Queued), StringComparison.Ordinal)).Select(t => string.Join('|', t.Split('|')[..2]))));
    }

    [TestMethod]
    [DataRow(AgentTurnStatus.Queued)]
    [DataRow(AgentTurnStatus.Running)]
    public async Task StopAsksARunningTurnToStopEndsAQueuedOneAndIncrementsItsVersionOnce(AgentTurnStatus status)
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{status}' WHERE [Id] = {sent.TurnId}");

        var stopped = await InScopeAsync<AgentChat, bool>(chat => chat.StopAsync(sent.ConversationPublicId, sent.TurnId, TestContext.CancellationToken));
        var again = await InScopeAsync<AgentChat, bool>(chat => chat.StopAsync(sent.ConversationPublicId, sent.TurnId, TestContext.CancellationToken));

        Assert.IsTrue(stopped);
        Assert.IsFalse(again, "A second Stop changes nothing more.");
        var after = status == AgentTurnStatus.Queued ? AgentTurnStatus.Cancelled : status;
        Assert.AreEqual($"{sent.TurnId}|{after}|{Now.AddSeconds(300):O}|True|1", Assert.ContainsSingle(await TurnsAsync()), "No worker holds a Queued turn, so Stop ends it at once.");
    }

    [TestMethod]
    public async Task TheLatestTurnReadIsTheConversationsNewestTurnOnlyAndNullForAConversationWithout()
    {
        var first = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Completed}' WHERE [Id] = {first.TurnId}");
        var second = await SendAsync(first.ConversationPublicId, Guid.NewGuid(), "And then?");
        var other = await SendAsync(null, Guid.NewGuid(), "Another conversation.");
        var ids = await InScopeAsync<IConversationRepository, int[]>(async conversations =>
        {
            var owned = await conversations.GetOwnedAsync(first.ConversationPublicId, _owner, c => c.Id, TestContext.CancellationToken);
            var latest = await conversations.GetLatestTurnAsync(owned, t => new { t.Id, t.Status }, TestContext.CancellationToken);
            var none = await conversations.GetLatestTurnAsync(int.MaxValue, t => new { t.Id, t.Status }, TestContext.CancellationToken);
            return [latest!.Id, (int)latest.Status, none is null ? 0 : 1];
        });

        Assert.AreNotEqual(first.TurnId, other.TurnId);
        CollectionAssert.AreEqual(new[] { second.TurnId, (int)AgentTurnStatus.Queued, 0 }, ids);
    }

    [TestMethod]
    public async Task StopChangesNothingOnAFinishedTurn()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Completed}' WHERE [Id] = {sent.TurnId}");

        var stopped = await InScopeAsync<AgentChat, bool>(chat => chat.StopAsync(sent.ConversationPublicId, sent.TurnId, TestContext.CancellationToken));

        Assert.IsFalse(stopped);
        Assert.AreEqual($"{sent.TurnId}|{AgentTurnStatus.Completed}|{Now.AddSeconds(300):O}|False|0", Assert.ContainsSingle(await TurnsAsync()));
    }

    [TestMethod]
    public async Task StopOfAnotherPersonsTurnAnswersAsNotFoundAndChangesNothing()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        var someoneElse = await InScopeAsync<UserRegistration, int>(r => r.RegisterAsync(Guid.NewGuid(), [AppRoles.Requester], TestContext.CancellationToken));
        _user.UserId = someoneElse;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            InScopeAsync<AgentChat, bool>(chat => chat.StopAsync(sent.ConversationPublicId, sent.TurnId, TestContext.CancellationToken)));

        Assert.AreEqual(ConversationErrorCodes.NotFound, error.Code);
        Assert.AreEqual($"{sent.TurnId}|{AgentTurnStatus.Queued}|{Now.AddSeconds(300):O}|False|0", Assert.ContainsSingle(await TurnsAsync()));
    }

    private Task<MessageSent> SendAsync(Guid? conversationPublicId, Guid key, string text) =>
        InScopeAsync<AgentChat, MessageSent>(chat => chat.SendAsync(new SendMessage(conversationPublicId, key, text), TestContext.CancellationToken));

    private Task<List<string>> ConversationsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<Conversation>().OrderBy(c => c.Id).Select(c => new { c.PublicId, c.OwnerUserId, c.Status }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(c => $"{c.PublicId}|{c.OwnerUserId}|{c.Status}"));

    private Task<List<string>> MessagesAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<ConversationMessage>().OrderBy(m => m.Sequence).Select(m => new { m.Sequence, m.Origin }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(m => $"{m.Sequence}|{m.Origin}"));

    private Task<List<string>> TurnsAsync() =>
        InScopeAsync<PlatformDbContext, List<string>>(async db =>
            (await db.Set<AgentTurn>().OrderBy(t => t.Id).Select(t => new { t.Id, t.Status, t.DeadlineUtc, t.CancelRequested, t.Version }).ToListAsync(TestContext.CancellationToken))
                .ConvertAll(t => $"{t.Id}|{t.Status}|{t.DeadlineUtc:O}|{t.CancelRequested}|{t.Version}"));

    private Task SqlAsync(string sql) =>
        InScopeAsync<PlatformDbContext>(db => db.Database.ExecuteSqlRawAsync(sql, TestContext.CancellationToken));

    private async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private async Task InScopeAsync<TService>(Func<TService, Task> operation)
        where TService : notnull
    {
        await using var scope = _services!.CreateAsyncScope();
        await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // Lets another Send run to its commit after this one read the conversation and before it saves.
    private sealed class HookedConversations(IConversationRepository inner) : IConversationRepository
    {
        private Func<Task>? _afterSendLoad;

        public Func<Task>? AfterSendLoad { init => _afterSendLoad = value; }

        public async Task<ConversationForSend?> GetOwnedForSendAsync(Guid publicId, int ownerUserId, CancellationToken cancellationToken)
        {
            var loaded = await inner.GetOwnedForSendAsync(publicId, ownerUserId, cancellationToken);
            if (Interlocked.Exchange(ref _afterSendLoad, null) is { } other)
            {
                await other();
            }

            return loaded;
        }

        public void Add(Conversation conversation) => inner.Add(conversation);

        public void AddMessage(ConversationMessage message) => inner.AddMessage(message);

        public void AddTurn(AgentTurn turn) => inner.AddTurn(turn);

        public Task<SendKeyUse?> FindSendAsync(Guid messageKey, Guid turnKey, CancellationToken cancellationToken) => inner.FindSendAsync(messageKey, turnKey, cancellationToken);

        public Task<bool> HasActiveTurnAsync(Guid publicId, CancellationToken cancellationToken) => inner.HasActiveTurnAsync(publicId, cancellationToken);

        public Task<TResult?> GetLatestTurnAsync<TResult>(int conversationId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetLatestTurnAsync(conversationId, selector, cancellationToken);

        public Task<bool> IsPromptVersionRetiredAsync(string promptVersion, DateTimeOffset idleSinceUtc, CancellationToken cancellationToken) =>
            inner.IsPromptVersionRetiredAsync(promptVersion, idleSinceUtc, cancellationToken);

        public Task<int> RequestStopAsync(int turnId, int conversationId, CancellationToken cancellationToken) => inner.RequestStopAsync(turnId, conversationId, cancellationToken);

        public Task<Conversation?> GetForUpdateAsync(int conversationId, CancellationToken cancellationToken) => inner.GetForUpdateAsync(conversationId, cancellationToken);

        public Task<TResult?> GetOwnedAsync<TResult>(Guid publicId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetOwnedAsync(publicId, ownerUserId, selector, cancellationToken);

        public Task<TResult?> GetOwnedByIdAsync<TResult>(int conversationId, int ownerUserId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetOwnedByIdAsync(conversationId, ownerUserId, selector, cancellationToken);

        public Task<Guid?> FindOpenForRequestAsync(int ownerUserId, int changeRequestId, CancellationToken cancellationToken) =>
            inner.FindOpenForRequestAsync(ownerUserId, changeRequestId, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListBoundToRequestAsync<TResult>(int changeRequestId, Expression<Func<Conversation, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListBoundToRequestAsync(changeRequestId, selector, cancellationToken);

        public Task<IReadOnlyList<MessageLength>> ListOwnedMessageLengthsAsync(int conversationId, int ownerUserId, int afterSequence, int maxCount, CancellationToken cancellationToken) =>
            inner.ListOwnedMessageLengthsAsync(conversationId, ownerUserId, afterSequence, maxCount, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListOwnedMessagesAsync<TResult>(
            int conversationId, int ownerUserId, int afterSequence, int throughSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListOwnedMessagesAsync(conversationId, ownerUserId, afterSequence, throughSequence, maxCount, selector, cancellationToken);

        public Task<IReadOnlyList<int>> ListRetentionCandidatesAsync(int afterConversationId, DateTimeOffset lastActivityBeforeUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.ListRetentionCandidatesAsync(afterConversationId, lastActivityBeforeUtc, maxCount, cancellationToken);

        public Task<int> DeleteExpiredAsync(int conversationId, int retentionDays, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
            inner.DeleteExpiredAsync(conversationId, retentionDays, nowUtc, cancellationToken);
    }
}
