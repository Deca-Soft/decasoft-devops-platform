using System.Linq.Expressions;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Application.Security;
using Decasoft.DevOpsPlatform.Application.Users;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.UnitTests.Inventory;
using Decasoft.DevOpsPlatform.UnitTests.Secrets;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.UnitTests.Conversations;

[TestClass]
public sealed class AgentTurnLifecycleTests
{
    private const int Owner = 7;
    private const int TurnId = 11;

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SessionIssued = Now.AddHours(-1);
    private static readonly Guid Lease = Guid.Parse("4b1c2d3e-0000-4000-8000-000000000001");

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task AValidTicketPassesEveryCheck()
    {
        var setup = new Setup();

        await setup.Leases.VerifyAsync(setup.Ticket(), TurnId, TestContext.CancellationToken);

        Assert.AreEqual(AgentTurnStatus.Running, setup.Turn.Status);
    }

    [TestMethod]
    public async Task ATurnItsLeaseAlreadyEndedPassesOnlyTheFinishCheckSoALostFinishCanBeSentAgain()
    {
        var setup = new Setup();
        await setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(AgentTurnStatus.Completed, null, null), TestContext.CancellationToken);

        await setup.Leases.VerifyForFinishAsync(setup.Ticket(), TurnId, TestContext.CancellationToken);
        var other = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Leases.VerifyAsync(setup.Ticket(), TurnId, TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.TicketRejected, other.Code);
    }

    [TestMethod]
    public async Task AFinishedReviewTurnHandsItsStepEndToTheChainAndAChatTurnDoesNot()
    {
        var chat = new Setup();
        var review = new Setup();
        Set(review.Turn, nameof(AgentTurn.Kind), AgentTurnKind.Review);
        Set(review.Turn, nameof(AgentTurn.ChainId), (int?)7);
        Set(review.Turn, nameof(AgentTurn.Step), (byte?)2);

        await chat.Finish.FinishAsync(chat.Ticket(), new FinishTurn(AgentTurnStatus.TimedOut, null, null), TestContext.CancellationToken);
        await review.Finish.FinishAsync(review.Ticket(), new FinishTurn(AgentTurnStatus.TimedOut, null, null), TestContext.CancellationToken);

        Assert.IsEmpty(chat.ReviewEnds.Ended);
        var (conversationId, ended) = Assert.ContainsSingle(review.ReviewEnds.Ended);
        Assert.AreEqual($"{review.Turn.ConversationId}|7|2|{AgentTurnStatus.TimedOut}|{AgentErrors.TurnTimedOut}", $"{conversationId}|{ended.ChainId}|{ended.Step}|{ended.Status}|{ended.ErrorCode}");
    }

    [TestMethod]
    public async Task ATicketForAnotherTurnIsRefused()
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Leases.VerifyAsync(setup.Ticket(), TurnId + 1, TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.TicketRejected, error.Code);
    }

    [TestMethod]
    public async Task ATicketWhoseLeaseIsNoLongerTheTurnsIsRefused()
    {
        var setup = new Setup();
        var ticket = setup.Ticket();
        Set(setup.Turn, nameof(AgentTurn.LeaseOwner), Guid.NewGuid());

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Leases.VerifyAsync(ticket, TurnId, TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.TicketRejected, error.Code);
        Assert.AreEqual(AgentTurnStatus.Running, setup.Turn.Status, "A stale worker's ticket ends nothing.");
    }

    [TestMethod]
    public async Task ATicketIssuedBeforeThePersonsSessionsWereEndedIsRefusedAndTheTurnFailsWithThatCode()
    {
        var setup = new Setup();
        setup.Users.Revoke(Owner, SessionIssued.AddMinutes(5));

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() => setup.Leases.VerifyAsync(setup.Ticket(), TurnId, TestContext.CancellationToken));

        Assert.AreEqual($"{AuthErrorCodes.SessionEnded}|{DomainErrorKind.Forbidden}", $"{error.Code}|{error.Kind}");
        Assert.AreEqual($"{AgentTurnStatus.Failed}|{AuthErrorCodes.SessionEnded}", $"{setup.Turn.Status}|{setup.Turn.ErrorCode}");
    }

    [TestMethod]
    public async Task ATicketOfATurnSentFromNoSessionIsRefused()
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Leases.VerifyAsync(setup.Ticket() with { SessionIssuedAtUtc = null }, TurnId, TestContext.CancellationToken));

        Assert.AreEqual(AuthErrorCodes.SessionEnded, error.Code);
    }

    [TestMethod]
    public async Task AThirdCountedRefusalClosesTheConversationWithRefusals()
    {
        var setup = new Setup(countedRefusals: 2);

        var finished = await setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(AgentTurnStatus.Refused, null, "cyber"), TestContext.CancellationToken);

        Assert.AreEqual($"{AgentTurnStatus.Refused}|{AgentErrors.ModelRefused}", $"{finished.Status}|{finished.ErrorCode}");
        Assert.AreEqual($"3|{ConversationStatus.Closed}|{Conversation.RefusalsCloseReason}", $"{setup.Conversation.CountedRefusals}|{setup.Conversation.Status}|{setup.Conversation.CloseReason}");
        var entry = Assert.ContainsSingle(setup.Store.Ledger);
        Assert.AreEqual($"{AgentAuditEntries.ModelRefusedAction}|cyber|{TurnId}|{Owner}", $"{entry.Action}|{entry.OutcomeCode}|{entry.AgentTurnId}|{entry.ActorUserId}");
        Assert.AreEqual("""{"counted":true}""", entry.ChangeJson);
    }

    [TestMethod]
    public async Task ARefusalInATurnWhoseToolResultsCarriedUntrustedContentIsNotCounted()
    {
        var setup = new Setup(countedRefusals: 2);
        setup.Turns.Untrusted.Add(TurnId);

        await setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(AgentTurnStatus.Refused, null, "cyber"), TestContext.CancellationToken);

        Assert.AreEqual($"2|{ConversationStatus.Open}", $"{setup.Conversation.CountedRefusals}|{setup.Conversation.Status}");
        Assert.AreEqual("""{"counted":false}""", Assert.ContainsSingle(setup.Store.Ledger).ChangeJson);
    }

    [TestMethod]
    public async Task AFinishRepeatedWithTheSameOutcomeAnswersAsTheFirstAndChangesNothingMore()
    {
        var setup = new Setup();
        var command = new FinishTurn(AgentTurnStatus.Refused, null, "cyber");

        var first = await setup.Finish.FinishAsync(setup.Ticket(), command, TestContext.CancellationToken);
        var versions = $"{setup.Turn.Version}|{setup.Conversation.Version}|{setup.Conversation.CountedRefusals}";
        var again = await setup.Finish.FinishAsync(setup.Ticket(), command, TestContext.CancellationToken);

        Assert.AreEqual(first, again);
        Assert.AreEqual(versions, $"{setup.Turn.Version}|{setup.Conversation.Version}|{setup.Conversation.CountedRefusals}");
        Assert.HasCount(1, setup.Store.Ledger);
    }

    [TestMethod]
    public async Task ATimedOutFinishStoresTheTimedOutCodeAndARepeatAnswersTheSame()
    {
        var setup = new Setup();
        var command = new FinishTurn(AgentTurnStatus.TimedOut, null, null);

        var first = await setup.Finish.FinishAsync(setup.Ticket(), command, TestContext.CancellationToken);
        var again = await setup.Finish.FinishAsync(setup.Ticket(), command, TestContext.CancellationToken);

        Assert.AreEqual($"{AgentTurnStatus.TimedOut}|{AgentErrors.TurnTimedOut}", $"{setup.Turn.Status}|{setup.Turn.ErrorCode}");
        Assert.AreEqual(first, again);
    }

    [TestMethod]
    public async Task AFinishWithAnotherOutcomeAfterTheFirstIsRefused()
    {
        var setup = new Setup();
        await setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(AgentTurnStatus.Completed, null, null), TestContext.CancellationToken);

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(AgentTurnStatus.Failed, "agent.busy", null), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.LeaseLost, error.Code);
        Assert.AreEqual(AgentTurnStatus.Completed, setup.Turn.Status);
    }

    [TestMethod]
    [DataRow(AgentTurnStatus.Cancelled, null, DisplayName = "Cancelled without Stop")]
    [DataRow(AgentTurnStatus.Failed, null, DisplayName = "Failed without a code")]
    [DataRow(AgentTurnStatus.Failed, "Not A Code", DisplayName = "Failed with free text")]
    [DataRow(AgentTurnStatus.Completed, "agent.busy", DisplayName = "Completed with a code")]
    [DataRow(AgentTurnStatus.Interrupted, null, DisplayName = "Interrupted, which only a claim decides")]
    public async Task AFinishTheTurnCantEndWithIsRefusedAndChangesNothing(AgentTurnStatus outcome, string? code)
    {
        var setup = new Setup();

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Finish.FinishAsync(setup.Ticket(), new FinishTurn(outcome, code, null), TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.FinishInvalid, error.Code);
        Assert.AreEqual(AgentTurnStatus.Running, setup.Turn.Status);
    }

    [TestMethod]
    public async Task ABudgetThatRefusesMakesReserveRefuseWithLimitRefusedAndCountsNoModelCall()
    {
        var setup = new Setup();
        var version = setup.Turn.Version;

        var error = await Assert.ThrowsExactlyAsync<DomainException>(() =>
            setup.Reserve(new RefusingBudget()).ReserveAsync(setup.Ticket(), sequence: 1, attempt: 1, afterSequence: 0, TestContext.CancellationToken));

        Assert.AreEqual(AgentErrors.LimitRefused, error.Code);
        Assert.AreEqual($"0|{version}|{Now.AddMinutes(3):O}", $"{setup.Turn.ModelCalls}|{setup.Turn.Version}|{setup.Turn.LeaseExpiresAtUtc:O}");
    }

    [TestMethod]
    public async Task ABudgetThatGrantsMakesReserveCountTheModelCallAndRenewTheLease()
    {
        var setup = new Setup();

        var reserved = await setup.Reserve(new UnmeteredModelCallBudget(new AgentLimits())).ReserveAsync(setup.Ticket(), sequence: 1, attempt: 1, afterSequence: 0, TestContext.CancellationToken);

        Assert.AreEqual(8_000, reserved.MaxTokens);
        Assert.AreEqual($"1|{Now.AddSeconds(210):O}", $"{setup.Turn.ModelCalls}|{setup.Turn.LeaseExpiresAtUtc:O}");
    }

    [TestMethod]
    public async Task AReviewTurnReservesOnTheRequestReviewScopeForTheReviewMaxTokens()
    {
        var setup = new Setup();
        Set(setup.Turn, nameof(AgentTurn.Kind), AgentTurnKind.Review);
        var budget = new RecordingBudget(new UnmeteredModelCallBudget(new AgentLimits { ReviewMaxTokens = 3_000 }));

        var reserved = await setup.Reserve(budget).ReserveAsync(setup.Ticket(), sequence: 1, attempt: 1, afterSequence: 0, TestContext.CancellationToken);

        Assert.AreEqual($"3000|{ModelCallScope.RequestReview}", $"{reserved.MaxTokens}|{budget.Scope}");
    }

    [TestMethod]
    public async Task AReviewStepIsChargedToTheRequestersUserCounterWhoeverHoldsItsTicket()
    {
        var setup = new Setup();
        Set(setup.Turn, nameof(AgentTurn.Kind), AgentTurnKind.Review);
        setup.Turns.ReviewRequester = Owner + 40;
        var budget = new RecordingBudget(new UnmeteredModelCallBudget(new AgentLimits()));

        await setup.Reserve(budget).ReserveAsync(setup.Ticket(), sequence: 1, attempt: 1, afterSequence: 0, TestContext.CancellationToken);

        Assert.AreEqual(Owner + 40, budget.UserId, "An approver-side step charges the requester (docs/23 §15 item 8), not the approver on the ticket.");
    }

    [TestMethod]
    public async Task AChatTurnReservesOnTheChatScope()
    {
        var setup = new Setup();
        var budget = new RecordingBudget(new UnmeteredModelCallBudget(new AgentLimits { ReviewMaxTokens = 3_000 }));

        var reserved = await setup.Reserve(budget).ReserveAsync(setup.Ticket(), sequence: 1, attempt: 1, afterSequence: 0, TestContext.CancellationToken);

        Assert.AreEqual($"8000|{ModelCallScope.Chat}", $"{reserved.MaxTokens}|{budget.Scope}");
    }

    private sealed class RecordingBudget(IModelCallBudget inner) : IModelCallBudget
    {
        public ModelCallScope? Scope { get; private set; }

        public int? UserId { get; private set; }

        public Task<ModelCallBudget> ReserveAsync(ModelCallBudgetRequest request, CancellationToken cancellationToken)
        {
            Scope = request.Scope;
            UserId = request.UserId;
            return inner.ReserveAsync(request, cancellationToken);
        }

        public Task<long?> SettleAsync(ModelCallBudgetRequest request, string? usageJson, string? servedModel, CancellationToken cancellationToken) =>
            inner.SettleAsync(request, usageJson, servedModel, cancellationToken);
    }

    private static void Set(object target, string property, object? value) => target.GetType().GetProperty(property)!.SetValue(target, value);

    private sealed class RefusingBudget : IModelCallBudget
    {
        public Task<ModelCallBudget> ReserveAsync(ModelCallBudgetRequest request, CancellationToken cancellationToken) =>
            throw AgentErrors.LimitRefusedError("budget");

        public Task<long?> SettleAsync(ModelCallBudgetRequest request, string? usageJson, string? servedModel, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Setup
    {
        public Setup(int countedRefusals = 0)
        {
            Conversation = Conversation.Start(Guid.NewGuid(), Owner, Now.AddMinutes(-10));
            Set(Conversation, nameof(Conversation.CountedRefusals), countedRefusals);
            var conversationId = Store.Add(Conversation);
            Turn = AgentTurn.QueueChat(Guid.NewGuid(), conversationId, Now.AddMinutes(4), Now.AddMinutes(-1), UserRoles.Requester, SessionIssued);
            Set(Turn, nameof(AgentTurn.Id), TurnId);
            Set(Turn, nameof(AgentTurn.Status), AgentTurnStatus.Running);
            Set(Turn, nameof(AgentTurn.LeaseOwner), Lease);
            Set(Turn, nameof(AgentTurn.LeaseExpiresAtUtc), Now.AddMinutes(3));
            Set(Turn, nameof(AgentTurn.Attempt), (byte)1);
            Turns.Rows.Add(Turn);
            Users.Register(Owner);
            var time = new FakeTimeProvider(Now);
            Finish = new AgentTurnFinish(
                Turns, Store, Store, Store, new AgentTurnEnds(new AgentToolResults(new FakeToolCalls(), Turns, Store, Store, Store, time), ReviewEnds), time, new RecordingLogger<AgentTurnFinish>());
            Leases = new AgentTurnLeases(Turns, new UserSessions(Users, Store, new SessionEndNotifier(new RecordingLogger<SessionEndNotifier>()), time), Finish, new AgentLimits(), time);
        }

        public FakeConversationStore Store { get; } = new();

        public FakeAgentTurns Turns { get; } = new();

        public RecordingReviewEnds ReviewEnds { get; } = new();

        public SessionUsers Users { get; } = new();

        public Conversation Conversation { get; }

        public AgentTurn Turn { get; }

        public AgentTurnFinish Finish { get; }

        public AgentTurnLeases Leases { get; }

        public AgentModelCallReserve Reserve(IModelCallBudget budget)
        {
            var time = new FakeTimeProvider(Now);
            var gate = new AgentMessageGate(
                ScanAnswers.Scanner(ScanAnswers.Finishing), Store, Store, new SessionUser(Owner, SessionIssued, AppRoles.Requester), new AgentLimits(), time, new RecordingLogger<AgentMessageGate>());
            return new AgentModelCallReserve(Turns, Turns, Store, budget, gate, new AgentLimits(), time);
        }

        public AgentTicket Ticket() =>
            new(Owner, Guid.NewGuid(), UserRoles.Requester, Turn.ConversationId, TurnId, Lease, SessionIssued, Turn.DeadlineUtc);
    }
}

/// <summary>
/// The turn rows a lease check, a heartbeat, a finish and the review sweep read; a claim's statements are SQL's and the SQL tests run them. A tool
/// call's fence holds while <see cref="LeaseHeld"/> is true.
/// </summary>
internal sealed class FakeAgentTurns : IAgentTurnRepository, IReviewRepository
{
    public List<AgentTurn> Rows { get; } = [];

    public HashSet<int> Untrusted { get; } = [];

    public bool LeaseHeld { get; set; } = true;

    public int? ReviewRequester { get; set; }

    public int ToolCalls { get; private set; }

    public bool ExpiredReview { get; set; }

    public int ReviewSweeps { get; private set; }

    public Task<bool> FenceAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, CancellationToken cancellationToken) => Task.FromResult(LeaseHeld);

    public Task<bool> CountToolCallAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, int maxToolCalls, CancellationToken cancellationToken)
    {
        if (!LeaseHeld || ToolCalls >= maxToolCalls)
        {
            return Task.FromResult(false);
        }

        ToolCalls++;
        return Task.FromResult(true);
    }

    public Task<TResult?> GetAsync<TResult>(int turnId, Expression<Func<AgentTurn, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.Where(t => t.Id == turnId).Select(selector.Compile()).FirstOrDefault());

    public Task<AgentTurn?> GetForUpdateAsync(int turnId, CancellationToken cancellationToken) => Task.FromResult(Rows.FirstOrDefault(t => t.Id == turnId));

    public Task<bool> HasUntrustedToolResultAsync(int turnId, CancellationToken cancellationToken) => Task.FromResult(Untrusted.Contains(turnId));

    public Task<bool> RenewLeaseAsync(int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<LeasedTurn?> FindLeasedAsync(Guid claimKey, DateTimeOffset nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int?> FindReviewRequesterAsync(int turnId, CancellationToken cancellationToken) =>
        Task.FromResult(Rows.Any(t => t.Id == turnId && t.Kind == AgentTurnKind.Review) ? ReviewRequester ?? 0 : (int?)null);

    public Task<bool> PromptVersionExistsAsync(string promptVersion, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void AddPromptVersion(AgentPromptVersion promptVersion) => throw new NotSupportedException();

    public Task MarkPromptVersionClaimedAsync(string promptVersion, DateTimeOffset nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<int>> RetireConversationsAsync(string role, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> FailQueuedOfRetiredAsync(int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> FailReviewsOfRetiredAsync(DateTimeOffset nowUtc, DateTimeOffset idleSinceUtc, int maxCount, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredReviewsAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken)
    {
        ReviewSweeps++;
        return Task.FromResult<IReadOnlyList<EndedTurn>>([]);
    }

    public Task<bool> AnyExpiredReviewAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken) => Task.FromResult(ExpiredReview);

    public Task<bool> TryTakeReviewAsync(Guid claimKey, IReadOnlyList<ReviewerOffer> offers, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void AddChain(ReviewChain chain) => throw new NotSupportedException();

    public void AddStepStart(ReviewStepStart start) => throw new NotSupportedException();

    public void AddOutcome(ReviewStepOutcomeRecord outcome) => throw new NotSupportedException();

    public void AddFinding(ReviewFinding finding) => throw new NotSupportedException();

    public void AddAnswer(ReviewFindingAnswer answer) => throw new NotSupportedException();

    public void AddInformationalAck(ReviewInformationalAck acknowledgement) => throw new NotSupportedException();

    public Task<IReadOnlyList<RecordedAnswer>> ListAnswersAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> IsAcknowledgedAsync(int chainId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<TResult?> GetChainAsync<TResult>(int chainId, Expression<Func<ReviewChain, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ReviewChain?> FindChainByCreationKeyAsync(Guid creationKey, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ChainState>> ListChainsAsync(int changeRequestId, ReviewSide side, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<IReadOnlyList<StepEnd>>> ListRequesterOutcomesOfConversationAsync(int conversationId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<StepEnd>> ListOutcomesAsync(int chainId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<ChainFinding>> ListFindingsAsync(int chainId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<int, string>> ListEvidenceAsync(int chainId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TryCountChainStartAsync(int userId, DateOnly day, int max, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> CancelStoppedAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> InterruptExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<EndedTurn>> AbandonExpiredAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<bool> TryTakeAsync(Guid claimKey, string promptVersion, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListNewestContextAsync<TResult>(
        int conversationId, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    // The SQL statement's condition and effect, on the row in memory.
    public Task<bool> RenewForModelCallAsync(
        int turnId, Guid leaseOwner, DateTimeOffset nowUtc, DateTimeOffset leaseExpiresAtUtc, int sequence, int maxModelCalls, CancellationToken cancellationToken)
    {
        var turn = Rows.FirstOrDefault(t => t.Id == turnId && t.Status == AgentTurnStatus.Running && t.LeaseOwner == leaseOwner && t.LeaseExpiresAtUtc > nowUtc
            && t.DeadlineUtc > nowUtc && (sequence <= t.ModelCalls || sequence <= maxModelCalls));
        if (turn is null)
        {
            return Task.FromResult(false);
        }

        Set(turn, nameof(AgentTurn.LeaseExpiresAtUtc), (DateTimeOffset?)leaseExpiresAtUtc);
        Set(turn, nameof(AgentTurn.ModelCalls), Math.Max(turn.ModelCalls, sequence));
        Set(turn, nameof(AgentTurn.Version), turn.Version + 1);
        return Task.FromResult(true);
    }

    public Task<TResult?> FindModelCallAsync<TResult>(int turnId, int sequence, byte attempt, Expression<Func<AgentModelCall, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void AddModelCall(AgentModelCall modelCall) => throw new NotSupportedException();

    public Task<IReadOnlyList<TResult>> ListContextAfterAsync<TResult>(
        int conversationId, int afterSequence, int maxCount, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TResult>>([]);

    public Task<int> LastSequenceAsync(int conversationId, CancellationToken cancellationToken) => Task.FromResult(2);

    public Task<TResult?> FindMessageAsync<TResult>(Guid creationKey, Expression<Func<ConversationMessage, TResult>> selector, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private static void Set(AgentTurn turn, string property, object? value) => typeof(AgentTurn).GetProperty(property)!.SetValue(turn, value);
}

/// <summary>Each user's row as far as their sessions go.</summary>
internal sealed class SessionUsers : IUserRepository
{
    private readonly Dictionary<int, User> _users = [];

    public void Register(int userId)
    {
        var user = User.Register(Guid.NewGuid(), UserRoles.Requester, Now.AddDays(-1));
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, userId);
        _users[userId] = user;
    }

    public void Revoke(int userId, DateTimeOffset revokedAtUtc) => _users[userId].RevokeSessions(revokedAtUtc);

    public Task<TResult?> FindByIdAsync<TResult>(int userId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) =>
        Task.FromResult(_users.TryGetValue(userId, out var user) ? selector.Compile()(user) : default);

    public Task<TResult?> FindByObjectIdAsync<TResult>(Guid objectId, Expression<Func<User, TResult>> selector, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<User?> GetForUpdateAsync(int userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Add(User user) => throw new NotSupportedException();

    public Task<IReadOnlyList<int>> ListIdsSignedInWithAnyAsync(UserRoles roles, int maxCount, CancellationToken cancellationToken) => throw new NotSupportedException();

    private static DateTimeOffset Now => new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
}

/// <summary>Stands in for the review chain: what a turn's end handed it.</summary>
internal sealed class RecordingReviewEnds : IReviewTurnEnds
{
    public List<(int ConversationId, EndedReviewTurn Turn)> Ended { get; } = [];

    public Task EndedAsync(int conversationId, EndedReviewTurn turn, CancellationToken cancellationToken)
    {
        Ended.Add((conversationId, turn));
        return Task.CompletedTask;
    }
}
