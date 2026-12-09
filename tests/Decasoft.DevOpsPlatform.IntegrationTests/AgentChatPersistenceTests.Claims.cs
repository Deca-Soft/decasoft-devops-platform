using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

// Claim, lease and finish against real SQL (docs/23 §6.2): the conditional UPDATEs, the attempt cap and the retirement rule.
public sealed partial class AgentChatPersistenceTests
{
    private const string FirstVersion = "1111111111111111111111111111111111111111111111111111111111111111";
    private const string SecondVersion = "2222222222222222222222222222222222222222222222222222222222222222";

    [TestMethod]
    public async Task TwoClaimsAtOnceTakeOneTurnOnce()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var claims = await Task.WhenAll(ClaimAsync(first), ClaimAsync(second));

        var taken = Assert.ContainsSingle(claims.Where(c => c is not null));
        Assert.AreEqual(sent.TurnId, taken!.Turn.TurnId);
        Assert.AreEqual($"{AgentTurnStatus.Running}|1|{taken.Turn.LeaseOwner}", await TurnLeaseAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task AClaimWhoseCommitAnswerWasLostReturnsTheSameTurnWithTheSameLease()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        var key = Guid.NewGuid();

        _commits.LoseNextAnswer();
        var claimed = await ClaimAsync(key);
        var again = await ClaimAsync(key);

        Assert.AreEqual(1, _commits.Lost);
        Assert.AreEqual($"{sent.TurnId}|{key}|{Now.AddSeconds(210):O}|1", $"{claimed!.Turn.TurnId}|{claimed.Turn.LeaseOwner}|{claimed.Turn.LeaseExpiresAtUtc:O}|{claimed.Turn.Attempt}");
        Assert.AreEqual(claimed.Turn, again!.Turn);
        Assert.AreEqual($"{AgentTurnStatus.Running}|1|{key}", await TurnLeaseAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task AClaimsTicketOutlivesTheTurnsDeadlineByALeaseSoATimedOutFinishCanArrive()
    {
        await SendAsync(null, Guid.NewGuid(), "Hello.");

        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual(claimed!.Turn.DeadlineUtc + _limits.LeaseDuration, claimed.Ticket.ExpiresAtUtc);
    }

    [TestMethod]
    public async Task AClaimReturnsTheNewestInContextMessagesUpToTheCapAndSaysOlderOnesExist()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await SqlAsync(
            """
            DECLARE @conversation int = (SELECT [Id] FROM [Conversations]);
            WITH [n] AS (SELECT TOP (202) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS [i] FROM sys.all_objects)
            INSERT INTO [ConversationMessages] ([CreationKey], [ConversationId], [Sequence], [Role], [Origin], [ContentJson], [ContentSha256], [InContext], [CreatedAtUtc])
            SELECT NEWID(), @conversation, 1 + [i], N'User', N'Notice', N'[]', HASHBYTES('SHA2_256', '[]'), IIF([i] = 202, 0, 1), '2026-12-08T12:00:00+00:00'
            FROM [n];
            """);

        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual(sent.TurnId, claimed!.Turn.TurnId);
        Assert.AreEqual(
            $"{ConversationMessage.ReadMaxCount}|3|202|True",
            $"{claimed.Messages.Count}|{claimed.Messages[0].Sequence}|{claimed.Messages[^1].Sequence}|{claimed.OlderMessages}",
            "Sequences 1 to 202 are in context and 203 is not, so the newest 200 run from 3 to 202.");
    }

    [TestMethod]
    public async Task AClaimWhoseWindowWouldStartInsideAToolExchangeStartsItAtTheFirstUserMessage()
    {
        await SendAsync(null, Guid.NewGuid(), "Hello.");
        await SqlAsync(
            """
            DECLARE @conversation int = (SELECT [Id] FROM [Conversations]);
            WITH [n] AS (SELECT TOP (202) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS [i] FROM sys.all_objects)
            INSERT INTO [ConversationMessages] ([CreationKey], [ConversationId], [Sequence], [Role], [Origin], [ContentJson], [ContentSha256], [InContext], [CreatedAtUtc])
            SELECT NEWID(), @conversation, 1 + [i],
                CASE WHEN [i] = 20 THEN N'User' WHEN [i] % 2 = 1 THEN N'Assistant' ELSE N'User' END,
                CASE WHEN [i] = 20 THEN N'UserTyped' WHEN [i] % 2 = 1 THEN N'ModelResponse' ELSE N'ToolResults' END,
                N'[]', HASHBYTES('SHA2_256', '[]'), 1, '2026-12-08T12:00:00+00:00'
            FROM [n];
            """);

        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual(
            $"21|{MessageRole.User}|{MessageOrigin.UserTyped}|203|True",
            $"{claimed!.Messages[0].Sequence}|{claimed.Messages[0].Role}|{claimed.Messages[0].Origin}|{claimed.Messages[^1].Sequence}|{claimed.OlderMessages}",
            "The newest 200 start at 4, an assistant message whose earlier exchange was cut; the first message the person typed after it is 21.");
    }

    [TestMethod]
    public async Task AQueuedTurnPastItsDeadlineBecomesInterruptedAtClaimNotTimedOut()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        _time.Advance(TimeSpan.FromSeconds(301));

        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.IsNull(claimed);
        Assert.AreEqual($"{AgentTurnStatus.Interrupted}|{AgentErrors.TurnInterrupted}", await TurnEndAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task ARunningTurnWithAnExpiredLeasePastItsDeadlineBecomesInterruptedAtClaim()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        _time.Advance(TimeSpan.FromSeconds(301));

        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.IsNull(claimed);
        Assert.AreEqual($"{AgentTurnStatus.Interrupted}|{AgentErrors.TurnInterrupted}", await TurnEndAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task OneClaimInterruptsAtMostTwentyTurns()
    {
        for (var conversation = 0; conversation < 25; conversation++)
        {
            await SendAsync(null, Guid.NewGuid(), $"Conversation {conversation}.");
        }

        _time.Advance(TimeSpan.FromSeconds(301));

        await ClaimAsync(Guid.NewGuid());
        var afterOne = await StatusCountsAsync();
        await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual($"{AgentTurnStatus.Interrupted}:20,{AgentTurnStatus.Queued}:5", afterOne);
        Assert.AreEqual($"{AgentTurnStatus.Interrupted}:25", await StatusCountsAsync());
    }

    [TestMethod]
    public async Task ARunningTurnWhoseLeaseExpiredBeforeItsDeadlineIsClaimedAgainAsItsSecondAttempt()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        _time.Advance(TimeSpan.FromSeconds(211));
        var resumer = Guid.NewGuid();

        var claimed = await ClaimAsync(resumer);

        Assert.AreEqual($"{sent.TurnId}|2|{resumer}", $"{claimed!.Turn.TurnId}|{claimed.Turn.Attempt}|{claimed.Turn.LeaseOwner}");
        Assert.AreEqual($"{AgentTurnStatus.Running}|2|{resumer}", await TurnLeaseAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task AThirdClaimOfTheSameTurnFailsItAsAbandoned()
    {
        _limits = new AgentLimits { MessageDeadline = TimeSpan.FromSeconds(600) };
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        _time.Advance(TimeSpan.FromSeconds(211));
        await ClaimAsync(Guid.NewGuid());
        _time.Advance(TimeSpan.FromSeconds(211));

        var third = await ClaimAsync(Guid.NewGuid());

        Assert.IsNull(third);
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.TurnAbandoned}", await TurnEndAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task AClaimStampsTheConversationsPromptVersionWhenItIsNull()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");

        await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual(FirstVersion, await PromptVersionOfAsync(sent.ConversationPublicId));
    }

    [TestMethod]
    public async Task AClaimWithAnotherPromptVersionDoesNotTakeAConversationStampedWithAnEarlierOne()
    {
        var first = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        await FinishWithSqlAsync(first.TurnId);
        var next = await SendAsync(first.ConversationPublicId, Guid.NewGuid(), "And then?");

        var claimed = await ClaimAsync(Guid.NewGuid(), SecondVersion);

        Assert.IsNull(claimed);
        Assert.AreEqual($"{AgentTurnStatus.Queued}|", await TurnEndAsync(next.TurnId));
        Assert.AreEqual(FirstVersion, await PromptVersionOfAsync(first.ConversationPublicId));
    }

    [TestMethod]
    public async Task AVersionIdleTenMinutesWhileAnotherVersionOfItsRoleClaimsMakesItsConversationsReadOnlyAndFailsTheirQueuedTurn()
    {
        var first = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        await FinishWithSqlAsync(first.TurnId);
        var next = await SendAsync(first.ConversationPublicId, Guid.NewGuid(), "And then?");
        _time.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        await ClaimAsync(Guid.NewGuid(), SecondVersion);
        var refused = await Assert.ThrowsExactlyAsync<DomainException>(() => SendAsync(first.ConversationPublicId, Guid.NewGuid(), "Still there?"));

        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AgentErrors.PromptVersionRetired}", await TurnEndAsync(next.TurnId));
        Assert.AreEqual(
            $"{ConversationStatus.ReadOnly}|{Conversation.PromptVersionRetiredCloseReason}",
            await InScopeAsync<PlatformDbContext, string>(async db => (await db.Set<Conversation>().Select(c => new { c.Status, c.CloseReason }).SingleAsync(TestContext.CancellationToken)) is var c ? $"{c.Status}|{c.CloseReason}" : ""));
        Assert.AreEqual(AgentErrors.PromptVersionRetired, refused.Code);
    }

    [TestMethod]
    public async Task AVersionIdleTenMinutesIsNotRetiredWhileNoOtherVersionClaims()
    {
        var first = await SendAsync(null, Guid.NewGuid(), "Hello.");
        await ClaimAsync(Guid.NewGuid());
        await FinishWithSqlAsync(first.TurnId);
        _time.Advance(TimeSpan.FromHours(1));

        var next = await SendAsync(first.ConversationPublicId, Guid.NewGuid(), "Back after lunch.");
        var claimed = await ClaimAsync(Guid.NewGuid());

        Assert.AreEqual(next.TurnId, claimed!.Turn.TurnId);
    }

    [TestMethod]
    public async Task AFinishPreparedBeforeAHeartbeatGetsAConflictReadsAgainAndSucceeds()
    {
        var sent = await SendAsync(null, Guid.NewGuid(), "Hello.");
        var claimed = (await ClaimAsync(Guid.NewGuid()))!;
        var before = await TurnVersionAsync(sent.TurnId);
        var heartbeats = 0;

        var finished = await InScopeAsync<IServiceProvider, TurnFinished>(services =>
        {
            var hooked = new HeartbeatAfterLoad(services.GetRequiredService<IAgentTurnRepository>(), async () =>
            {
                heartbeats++;
                await InScopeAsync<AgentTurnLeases, HeartbeatAnswer>(leases => leases.HeartbeatAsync(claimed.Ticket, TestContext.CancellationToken));
            });
            return ActivatorUtilities.CreateInstance<AgentTurnFinish>(services, (IAgentTurnRepository)hooked)
                .FinishAsync(claimed.Ticket, new FinishTurn(AgentTurnStatus.Completed, null, null), TestContext.CancellationToken);
        });

        Assert.AreEqual(1, heartbeats, "The heartbeat ran between the first read and its save, and only then.");
        Assert.AreEqual($"{AgentTurnStatus.Completed}|", $"{finished.Status}|{finished.ErrorCode}");
        Assert.AreEqual(before + 2, await TurnVersionAsync(sent.TurnId), "The heartbeat's renewal and the finish each raised it once.");
    }

    private Task<ClaimedTurn?> ClaimAsync(Guid claimKey, string promptVersion = FirstVersion) =>
        InScopeAsync<AgentTurnClaims, ClaimedTurn?>(claims => claims.ClaimOnceAsync(new ClaimRequest(claimKey, promptVersion, 4_096, "claude-opus-5"), TestContext.CancellationToken));

    private Task FinishWithSqlAsync(int turnId) =>
        SqlAsync($"UPDATE [AgentTurns] SET [Status] = N'{AgentTurnStatus.Completed}' WHERE [Id] = {turnId}");

    private Task<string> TurnLeaseAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, string>(async db =>
            (await db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => new { t.Status, t.Attempt, t.LeaseOwner }).SingleAsync(TestContext.CancellationToken)) is var t
                ? $"{t.Status}|{t.Attempt}|{t.LeaseOwner}"
                : "");

    private Task<string> TurnEndAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, string>(async db =>
            (await db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => new { t.Status, t.ErrorCode }).SingleAsync(TestContext.CancellationToken)) is var t
                ? $"{t.Status}|{t.ErrorCode}"
                : "");

    private Task<int> TurnVersionAsync(int turnId) =>
        InScopeAsync<PlatformDbContext, int>(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.Version).SingleAsync(TestContext.CancellationToken));

    private Task<string?> PromptVersionOfAsync(Guid conversationPublicId) =>
        InScopeAsync<PlatformDbContext, string?>(db => db.Set<Conversation>().Where(c => c.PublicId == conversationPublicId).Select(c => c.PromptVersion).SingleAsync(TestContext.CancellationToken));

    private Task<string> StatusCountsAsync() =>
        InScopeAsync<PlatformDbContext, string>(async db => string.Join(',',
            (await db.Set<AgentTurn>().GroupBy(t => t.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(TestContext.CancellationToken))
                .OrderBy(g => g.Status.ToString(), StringComparer.Ordinal)
                .Select(g => $"{g.Status}:{g.Count}")));

    // Runs a heartbeat once, after the finish read the turn and before it saves.
    private sealed class HeartbeatAfterLoad(IAgentTurnRepository inner, Func<Task> heartbeat) : IAgentTurnRepository
    {
        private Func<Task>? _heartbeat = heartbeat;

        public async Task<AgentTurn?> GetForUpdateAsync(int turnId, CancellationToken cancellationToken)
        {
            var turn = await inner.GetForUpdateAsync(turnId, cancellationToken);
            if (Interlocked.Exchange(ref _heartbeat, null) is { } run)
            {
                await run();
            }

            return turn;
        }

        public Task<LeasedTurn?> FindLeasedAsync(Guid claimKey, DateTimeOffset nowUtc, CancellationToken cancellationToken) => inner.FindLeasedAsync(claimKey, nowUtc, cancellationToken);

        public Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken) => inner.FindReviewRequesterAsync(turnId, cancellationToken);

        public Task<bool> PromptVersionExistsAsync(string promptVersion, CancellationToken cancellationToken) => inner.PromptVersionExistsAsync(promptVersion, cancellationToken);

        public void AddPromptVersion(AgentPromptVersion promptVersion) => inner.AddPromptVersion(promptVersion);

        public Task MarkPromptVersionClaimedAsync(string promptVersion, DateTimeOffset nowUtc, CancellationToken cancellationToken) =>
            inner.MarkPromptVersionClaimedAsync(promptVersion, nowUtc, cancellationToken);

        public Task<IReadOnlyList<int>> RetireConversationsAsync(string role, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.RetireConversationsAsync(role, idleSinceUtc, maxCount, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> FailQueuedOfRetiredAsync(int maxCount, CancellationToken cancellationToken) => inner.FailQueuedOfRetiredAsync(maxCount, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> FailReviewsOfRetiredAsync(DateTimeOffset nowUtc, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.FailReviewsOfRetiredAsync(nowUtc, idleSinceUtc, maxCount, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.InterruptExpiredReviewsAsync(nowUtc, maxCount, cancellationToken);

        public Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) => inner.AnyExpiredReviewAsync(nowUtc, cancellationToken);

        public Task<bool> TryTakeReviewAsync(Guid claimKey, IReadOnlyList<ReviewerOffer> offers, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
            inner.TryTakeReviewAsync(claimKey, offers, nowUtc, leaseExpiresAtUtc, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> CancelStoppedAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.CancelStoppedAsync(nowUtc, maxCount, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> InterruptExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.InterruptExpiredAsync(nowUtc, maxCount, cancellationToken);

        public Task<IReadOnlyList<EndedTurn>> AbandonExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) =>
            inner.AbandonExpiredAsync(nowUtc, maxCount, cancellationToken);

        public Task<bool> TryTakeAsync(Guid claimKey, string promptVersion, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
            inner.TryTakeAsync(claimKey, promptVersion, nowUtc, leaseExpiresAtUtc, cancellationToken);

        public Task<IReadOnlyList<TResult>> ListNewestContextAsync<TResult>(
            int conversationId, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListNewestContextAsync(conversationId, maxCount, selector, cancellationToken);

        public Task<bool> RenewLeaseAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
            inner.RenewLeaseAsync(turnId, leaseOwner, nowUtc, leaseExpiresAtUtc, cancellationToken);

        public Task<TResult?> GetAsync<TResult>(int turnId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken) =>
            inner.GetAsync(turnId, selector, cancellationToken);

        public Task<bool> HasUntrustedToolResultAsync(int turnId, CancellationToken cancellationToken) => inner.HasUntrustedToolResultAsync(turnId, cancellationToken);

        public Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken) => inner.FenceAsync(turnId, leaseOwner, nowUtc, cancellationToken);

        public Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken) =>
            inner.CountToolCallAsync(turnId, leaseOwner, nowUtc, maxToolCalls, cancellationToken);

        public Task<bool> RenewForModelCallAsync(
            int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, int sequence, int maxModelCalls, CancellationToken cancellationToken) =>
            inner.RenewForModelCallAsync(turnId, leaseOwner, nowUtc, leaseExpiresAtUtc, sequence, maxModelCalls, cancellationToken);

        public Task<TResult?> FindModelCallAsync<TResult>(int turnId, int sequence, byte attempt, Expression<Func<AgentModelCall, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindModelCallAsync(turnId, sequence, attempt, selector, cancellationToken);

        public void AddModelCall(AgentModelCall modelCall) => inner.AddModelCall(modelCall);

        public Task<IReadOnlyList<TResult>> ListContextAfterAsync<TResult>(
            int conversationId, int afterSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
            inner.ListContextAfterAsync(conversationId, afterSequence, maxCount, selector, cancellationToken);

        public Task<int> LastSequenceAsync(int conversationId, CancellationToken cancellationToken) => inner.LastSequenceAsync(conversationId, cancellationToken);

        public Task<TResult?> FindMessageAsync<TResult>(Guid creationKey, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
            inner.FindMessageAsync(creationKey, selector, cancellationToken);
    }
}
