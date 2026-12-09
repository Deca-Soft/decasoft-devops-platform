using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Domain.Abstractions;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Domain.Users;
using Decasoft.DevOpsPlatform.Infrastructure.Persistence;
using Decasoft.DevOpsPlatform.WebTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Decasoft.DevOpsPlatform.IntegrationTests;

/// <summary>
/// The Internal Agent API's turn lifecycle on the real web host over a throwaway database: the Agents host's calls scripted
/// with locally minted tokens, the person's Send and Stop through the circuit runner after a real sign-in.
/// </summary>
[TestClass]
[TestCategory("LocalOnly")]
[CIOptInCondition(TestSqlServer.EnabledVariable)]
public sealed partial class AgentTurnApiTests : IDisposable
{
    private const string PromptVersion = "3333333333333333333333333333333333333333333333333333333333333333";
    private const string ClaimPath = "/internal/v1/agent/turns/claim";

    private readonly FakeTimeProvider _time = new(TimeProvider.System.GetUtcNow());
    private readonly LocalEntra _entra = new() { Roles = ["Requester"] };
    private string? _connectionString;

    public TestContext TestContext { get; set; } = null!;

    public void Dispose() => _entra.Dispose();

    [TestInitialize]
    public async Task CreateDatabaseAsync()
    {
        if (Environment.GetEnvironmentVariable(TestSqlServer.EnabledVariable) != "1")
        {
            Assert.Inconclusive("SQL integration tests are off. Set DEVOPSAPP_SQL_TESTS=1 to run them locally.");
        }

        _connectionString = $"{TestSqlServer.ConnectionString};Database=DevopsAppTest_{Guid.NewGuid():N}";
        await InDatabaseAsync(db => db.Database.MigrateAsync(TestContext.CancellationToken));
    }

    [TestCleanup]
    public async Task DropDatabaseAsync()
    {
        if (_connectionString is not null)
        {
            await InDatabaseAsync(db => db.Database.EnsureDeletedAsync());
        }
    }

    [TestMethod]
    public async Task AClaimRepeatedWithTheSameClaimKeyReturnsTheLeaseItAlreadyGave()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "List my projects.");
        var key = Guid.NewGuid();

        using var first = await ClaimAsync(agents, key);
        using var again = await ClaimAsync(agents, key);

        var lease = await JsonAsync(first);
        var repeated = await JsonAsync(again);
        Assert.AreEqual(HttpStatusCode.OK, again.StatusCode);
        Assert.AreEqual($"{sent.TurnId}|{key}|1", $"{lease.GetProperty("turnId")}|{lease.GetProperty("leaseOwner")}|{lease.GetProperty("attempt")}");
        Assert.AreEqual(Lease(lease), Lease(repeated));
        Assert.AreEqual("1|User|UserTyped", Message(lease));
    }

    [TestMethod]
    public async Task AClaimWithTheAgentTurnedOffReturnsNoTurn()
    {
        await using var factory = Host(("Agent:Enabled", "false"));
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var turnId = await QueueWithoutSendAsync(factory, (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId);

        var claim = ClaimAsync(agents, Guid.NewGuid());
        using var answer = await PassThePollAsync(claim);

        Assert.AreEqual(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.AreEqual(AgentTurnStatus.Queued, await StatusOfAsync(turnId));
    }

    [TestMethod]
    public async Task AClaimWithNoQueuedTurnWaitsForThePollTimeThenReturnsNoTurn()
    {
        await using var factory = Host();
        using var agents = AgentsClient(factory);

        var claim = ClaimAsync(agents, Guid.NewGuid());
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.CancellationToken);
        var waiting = !claim.IsCompleted;
        using var answer = await PassThePollAsync(claim);

        Assert.IsTrue(waiting, "The claim waits while the poll time has not passed.");
        Assert.AreEqual(HttpStatusCode.NoContent, answer.StatusCode);
    }

    [TestMethod]
    public async Task ASendDuringAWaitingClaimWakesItBeforeThePollTimeEnds()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);

        var claim = ClaimAsync(agents, Guid.NewGuid());
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.CancellationToken);
        var waiting = !claim.IsCompleted;
        var sent = await SendAsync(circuit, "Wake up.");
        using var answer = await claim.WaitAsync(TimeSpan.FromSeconds(15), TestContext.CancellationToken);

        Assert.IsTrue(waiting);
        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode, "The fake clock never moved: only the Send could end the wait.");
        Assert.AreEqual(sent.TurnId, (await JsonAsync(answer)).GetProperty("turnId").GetInt32());
    }

    [TestMethod]
    public async Task TheHeartbeatReturnsCancelRequestedAfterStop()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;

        var before = await JsonAsync(await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket));
        await circuit.Runner.RunAsync<AgentChat, bool>((chat, ct) => chat.StopAsync(sent.ConversationPublicId, sent.TurnId, ct), TestContext.CancellationToken);
        var after = await JsonAsync(await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket));

        Assert.AreEqual("True|False", $"{before.GetProperty("renewed")}|{before.GetProperty("cancelRequested")}");
        Assert.AreEqual("True|True", $"{after.GetProperty("renewed")}|{after.GetProperty("cancelRequested")}");
    }

    [TestMethod]
    public async Task TheOwnersOpenChatHearsTheClaimTheReplyAndTheFinishOfItsConversationOnly()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var conversationId = await InDatabaseAsync(db => db.Set<Conversation>().Where(c => c.PublicId == sent.ConversationPublicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken));
        var notifier = factory.Services.GetRequiredService<AgentConversationNotifier>();
        var heard = 0;
        var heardByOthers = 0;
        using var chat = notifier.Subscribe(conversationId, () => Interlocked.Increment(ref heard));
        using var other = notifier.Subscribe(conversationId + 1, () => Interlocked.Increment(ref heardByOthers));

        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        var afterClaim = heard;
        using var complete = await PostAsync(
            agents, $"/internal/v1/agent/turns/{sent.TurnId}/model-calls/1/1/complete", ticket, new { role = "assistant", content = new[] { new { type = "text", text = "Hi." } }, stopReason = "end_turn" });
        var afterReply = heard;
        using var finish = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", ticket, new { outcome = "Completed" });

        Assert.AreEqual($"{HttpStatusCode.OK}|{HttpStatusCode.OK}", $"{complete.StatusCode}|{finish.StatusCode}");
        Assert.AreEqual("1|2|3|0", $"{afterClaim}|{afterReply}|{heard}|{heardByOthers}");
    }

    [TestMethod]
    public async Task AWorkerWhoseDeadlineFiredFinishesItsTurnAsTimedOutWithTheTimedOutCode()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        _time.Advance(TimeSpan.FromSeconds(200));
        using var renewed = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket);
        _time.Advance(TimeSpan.FromSeconds(101));

        using var finish = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", ticket, new { outcome = "TimedOut" });

        var finished = await JsonAsync(finish);
        Assert.AreEqual("True", $"{(await JsonAsync(renewed)).GetProperty("renewed")}");
        Assert.AreEqual(
            $"{HttpStatusCode.OK}|{AgentTurnStatus.TimedOut}|{AgentErrors.TurnTimedOut}",
            $"{finish.StatusCode}|{finished.GetProperty("status")}|{finished.GetProperty("errorCode")}",
            "The deadline (300 s) passed while the renewed lease still held the turn.");
    }

    [TestMethod]
    public async Task AHeartbeatAfterTheLeaseExpiredChangesNothingAndSaysSo()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        var version = await VersionOfAsync(sent.TurnId);
        _time.Advance(TimeSpan.FromSeconds(211));

        using var heartbeat = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket);

        Assert.AreEqual(HttpStatusCode.OK, heartbeat.StatusCode);
        Assert.AreEqual("False", $"{(await JsonAsync(heartbeat)).GetProperty("renewed")}");
        Assert.AreEqual(version, await VersionOfAsync(sent.TurnId));
    }

    [TestMethod]
    public async Task ACallWithALeaseThatNowBelongsToAnotherOwnerIsRefused()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var stale = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        _time.Advance(TimeSpan.FromSeconds(211));
        var current = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;

        using var heartbeat = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", stale);
        using var finish = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", stale, new { outcome = "Completed" });
        using var finishedByOwner = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", current, new { outcome = "Completed" });

        Assert.AreEqual($"{HttpStatusCode.Forbidden}|{AgentErrors.TicketRejected}", $"{heartbeat.StatusCode}|{(await JsonAsync(heartbeat)).GetProperty("code")}");
        Assert.AreEqual($"{HttpStatusCode.Forbidden}|{AgentErrors.TicketRejected}", $"{finish.StatusCode}|{(await JsonAsync(finish)).GetProperty("code")}");
        Assert.AreEqual($"{HttpStatusCode.OK}|{AgentTurnStatus.Completed}", $"{finishedByOwner.StatusCode}|{(await JsonAsync(finishedByOwner)).GetProperty("status")}");
    }

    [TestMethod]
    public async Task ATamperedTicketIsRefusedAndAFinishedTurnAnswersOnlyItsFinishAgain()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;

        using var tampered = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket[..^2] + (ticket[^2] == 'A' ? "B" : "A") + ticket[^1]);
        using var finished = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", ticket, new { outcome = "Completed" });
        using var finishedAgain = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", ticket, new { outcome = "Completed" });
        using var afterwards = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket);

        Assert.AreEqual($"{HttpStatusCode.Forbidden}|{AgentErrors.TicketRejected}", $"{tampered.StatusCode}|{(await JsonAsync(tampered)).GetProperty("code")}");
        Assert.AreEqual(HttpStatusCode.OK, finished.StatusCode);
        Assert.AreEqual($"{HttpStatusCode.OK}|{AgentTurnStatus.Completed}", $"{finishedAgain.StatusCode}|{(await JsonAsync(finishedAgain)).GetProperty("status")}", "A finish whose answer was lost is answered again.");
        Assert.AreEqual(HttpStatusCode.Forbidden, afterwards.StatusCode);
    }

    [TestMethod]
    public async Task AClaimThatEndsAnExpiredTurnTellsItsOpenChatEvenWhenItTakesNoTurn()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var conversationId = await ConversationIdAsync(sent);
        using var claimed = await ClaimAsync(agents, Guid.NewGuid());
        var heard = 0;
        using var chat = factory.Services.GetRequiredService<AgentConversationNotifier>().Subscribe(conversationId, () => Interlocked.Increment(ref heard));
        _time.Advance(TimeSpan.FromSeconds(301));

        var claim = ClaimAsync(agents, Guid.NewGuid());
        await WaitUntilAsync(() => heard > 0);
        using var answer = await PassThePollAsync(claim);

        Assert.AreEqual($"{HttpStatusCode.NoContent}|{AgentTurnStatus.Interrupted}", $"{answer.StatusCode}|{await StatusOfAsync(sent.TurnId)}");
        Assert.IsGreaterThanOrEqualTo(1, heard, "The open chat heard the interrupted turn while the claim still waited for one to take.");
    }

    [TestMethod]
    public async Task AStoppedQueuedTurnEndsAsStoppedAtOnceIsNeverClaimedAndItsOpenChatHearsIt()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var heard = 0;
        using var chat = factory.Services.GetRequiredService<AgentConversationNotifier>().Subscribe(await ConversationIdAsync(sent), () => Interlocked.Increment(ref heard));

        var stopped = await circuit.Runner.RunAsync<AgentChat, bool>((c, ct) => c.StopAsync(sent.ConversationPublicId, sent.TurnId, ct), TestContext.CancellationToken);
        var statusAfterStop = await StatusOfAsync(sent.TurnId);
        var heardAfterStop = heard;
        using var answer = await PassThePollAsync(ClaimAsync(agents, Guid.NewGuid()));

        Assert.AreEqual($"True|{AgentTurnStatus.Cancelled}|1", $"{stopped}|{statusAfterStop}|{heardAfterStop}");
        Assert.AreEqual($"{HttpStatusCode.NoContent}|{AgentTurnStatus.Cancelled}", $"{answer.StatusCode}|{await StatusOfAsync(sent.TurnId)}");
    }

    [TestMethod]
    public async Task AfterStopReserveAndAToolCallAreRefusedSoTheWorkerStopsBeforeItsNextStep()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        await circuit.Runner.RunAsync<AgentChat, bool>((c, ct) => c.StopAsync(sent.ConversationPublicId, sent.TurnId, ct), TestContext.CancellationToken);

        using var reserve = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/model-calls/1/1/reserve", ticket, new { afterSequence = 0 });
        using var tool = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/tool-calls/toolu_01", ticket);
        using var finish = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/finish", ticket, new { outcome = "Cancelled" });

        Assert.AreEqual(
            $"{HttpStatusCode.Conflict}|{AgentErrors.StopRequested}|{HttpStatusCode.Conflict}|{AgentErrors.StopRequested}",
            $"{reserve.StatusCode}|{(await JsonAsync(reserve)).GetProperty("code")}|{tool.StatusCode}|{(await JsonAsync(tool)).GetProperty("code")}");
        Assert.AreEqual($"{HttpStatusCode.OK}|{AgentTurnStatus.Cancelled}", $"{finish.StatusCode}|{await StatusOfAsync(sent.TurnId)}");
    }

    [TestMethod]
    public async Task ATurnFailedBecauseItsSendersSessionEndedIsPushedToItsOpenChat()
    {
        await using var factory = Host();
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var sent = await SendAsync(circuit, "Hello.");
        var ticket = (await JsonAsync(await ClaimAsync(agents, Guid.NewGuid()))).GetProperty("ticket").GetString()!;
        var heard = 0;
        using var chat = factory.Services.GetRequiredService<AgentConversationNotifier>().Subscribe(await ConversationIdAsync(sent), () => Interlocked.Increment(ref heard));
        _time.Advance(TimeSpan.FromSeconds(1));
        var userId = (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId;
        await InDatabaseAsync(db => db.Set<User>().Where(u => u.Id == userId).ExecuteUpdateAsync(set => set.SetProperty(u => u.SessionsRevokedAtUtc, _time.GetUtcNow()), TestContext.CancellationToken));

        using var heartbeat = await PostAsync(agents, $"/internal/v1/agent/turns/{sent.TurnId}/heartbeat", ticket);

        Assert.AreEqual($"{HttpStatusCode.Forbidden}|{AgentTurnStatus.Failed}|1", $"{heartbeat.StatusCode}|{await StatusOfAsync(sent.TurnId)}|{heard}");
    }

    [TestMethod]
    public async Task AReviewClaimWhoseInputCannotBeBuiltAnswersVersionUnreadableAndLogsTheTurnWithoutTheError()
    {
        var log = new LogRecorder();
        await using var factory = Host(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddScoped(_ => FailingReviewRepository.Create());
        });
        await using var circuit = await TestCircuit.SignInAndOpenAsync(factory, TestContext.CancellationToken);
        using var agents = AgentsClient(factory);
        var turnId = await QueueReviewTurnAsync(factory, (await circuit.RunReadingTheCurrentUserAsync(TestContext.CancellationToken)).UserId);

        using var answer = await agents.PostAsJsonAsync(
            ClaimPath,
            new
            {
                claimKey = Guid.NewGuid(),
                promptVersion = PromptVersion,
                promptBytes = 4_096,
                fallbackModels = "claude-opus-5",
                reviewers = new[] { new { reviewerRole = "Requester1", promptVersion = new string('4', 64), promptBytes = 2_048 } },
            },
            TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, answer.StatusCode);
        var claim = await JsonAsync(answer);
        Assert.AreEqual(
            $"{turnId}|Review|Null|{ReviewErrorCodes.VersionUnreadable}",
            $"{claim.GetProperty("turnId")}|{claim.GetProperty("kind")}|{claim.GetProperty("reviewInput").ValueKind}|{claim.GetProperty("reviewInputError")}");
        var line = log.Lines.Single(l => l.EventName == "ReviewInputUnbuilt");
        Assert.AreEqual($"ExceptionType=InvalidOperationException|TurnId={turnId}|", $"{string.Join('|', line.Values.Where(v => !v.StartsWith('{')).Order(StringComparer.Ordinal))}|{line.Exception}");
        Assert.DoesNotContain("can't be read", line.Everything, StringComparison.Ordinal);
    }

    private Task<int> ConversationIdAsync(MessageSent sent) =>
        InDatabaseAsync(db => db.Set<Conversation>().Where(c => c.PublicId == sent.ConversationPublicId).Select(c => c.Id).SingleAsync(TestContext.CancellationToken));

    private async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var tries = 0; tries < 100 && !condition(); tries++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.CancellationToken);
        }
    }

    private WebHostFactory Host(params (string Key, string Value)[] settings) => Host(services: null, settings);

    private WebHostFactory Host(Action<IServiceCollection>? services, params (string Key, string Value)[] settings)
    {
        var all = InternalAgentHost.ProductionSettings();
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        return new WebHostFactory(localEntra: _entra, internalAgentKeys: _entra, sqlConnectionString: _connectionString, timeProvider: _time, settings: all, configureServices: services);
    }

    private HttpClient AgentsClient(WebHostFactory factory)
    {
        var client = factory.CreateHttpsClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _entra.CreateAccessToken(InternalAgentHost.Issuer, InternalAgentHost.ClientId, InternalAgentHost.AppClaims()));
        return client;
    }

    private Task<HttpResponseMessage> ClaimAsync(HttpClient agents, Guid claimKey) =>
        agents.PostAsJsonAsync(ClaimPath, new { claimKey, promptVersion = PromptVersion, promptBytes = 4_096, fallbackModels = "claude-opus-5" }, TestContext.CancellationToken);

    private Task<HttpResponseMessage> PostAsync(HttpClient agents, string path, string ticket, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.Add("Agent-Ticket", ticket);
        return agents.SendAsync(request, TestContext.CancellationToken);
    }

    // The claim computed its end on the fake clock; moving it past that end, however late the claim started, ends the wait.
    private async Task<HttpResponseMessage> PassThePollAsync(Task<HttpResponseMessage> claim)
    {
        for (var tries = 0; tries < 100 && !claim.IsCompleted; tries++)
        {
            _time.Advance(TimeSpan.FromSeconds(26));
            await Task.WhenAny(claim, Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.CancellationToken));
        }

        return await claim;
    }

    private Task<MessageSent> SendAsync(TestCircuit circuit, string text) =>
        circuit.Runner.RunAsync<AgentChat, MessageSent>((chat, ct) => chat.SendAsync(new SendMessage(null, Guid.NewGuid(), text), ct), TestContext.CancellationToken);

    private async Task<int> QueueWithoutSendAsync(WebHostFactory factory, int ownerUserId, UserRoles senderRoles = UserRoles.None)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var conversations = scope.ServiceProvider.GetRequiredService<IConversationRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var conversation = Conversation.Start(Guid.NewGuid(), ownerUserId, _time.GetUtcNow());
        conversations.Add(conversation);
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        var turn = AgentTurn.QueueChat(Guid.NewGuid(), conversation.Id, _time.GetUtcNow().AddMinutes(5), _time.GetUtcNow(), senderRoles, _time.GetUtcNow().AddMinutes(-1));
        conversations.AddTurn(turn);
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        return turn.Id;
    }

    // The chain row only gives the claim its ticket user; the input is built through the host's review repository.
    private async Task<int> QueueReviewTurnAsync(WebHostFactory factory, int ownerUserId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var conversations = scope.ServiceProvider.GetRequiredService<IConversationRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var conversation = Conversation.Start(Guid.NewGuid(), ownerUserId, _time.GetUtcNow());
        conversations.Add(conversation);
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        var chainId = await InDatabaseAsync(db => db.Database.SqlQuery<int>(
            $"""
            ALTER TABLE [ReviewChains] NOCHECK CONSTRAINT [FK_ReviewChains_ChangeRequests_ChangeRequestId];
            INSERT INTO [ReviewChains] ([CreationKey], [ChangeRequestId], [RequestVersion], [Side], [Run], [StartedByUserId], [CreatedAtUtc])
            OUTPUT INSERTED.[Id] AS [Value] VALUES (NEWID(), 999999, 1, N'Requester', 1, {ownerUserId}, SYSUTCDATETIME());
            """).ToListAsync(TestContext.CancellationToken));
        var turn = AgentTurn.QueueReview(Guid.NewGuid(), conversation.Id, chainId.Single(), step: 1, "Requester1", _time.GetUtcNow().AddMinutes(5), _time.GetUtcNow(), UserRoles.Requester, _time.GetUtcNow().AddMinutes(-1));
        conversations.AddTurn(turn);
        await unitOfWork.SaveAsync(TestContext.CancellationToken);
        return turn.Id;
    }

    private Task<AgentTurnStatus> StatusOfAsync(int turnId) =>
        InDatabaseAsync(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.Status).SingleAsync(TestContext.CancellationToken));

    private Task<int> VersionOfAsync(int turnId) =>
        InDatabaseAsync(db => db.Set<AgentTurn>().Where(t => t.Id == turnId).Select(t => t.Version).SingleAsync(TestContext.CancellationToken));

    private async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        (await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(TestContext.CancellationToken), cancellationToken: TestContext.CancellationToken)).RootElement.Clone();

    private static string Lease(JsonElement claim) =>
        $"{claim.GetProperty("turnId")}|{claim.GetProperty("leaseOwner")}|{claim.GetProperty("leaseExpiresAtUtc")}|{claim.GetProperty("attempt")}";

    private static string Message(JsonElement claim) =>
        Assert.ContainsSingle(claim.GetProperty("messages").EnumerateArray().ToList()) is var m
            ? $"{m.GetProperty("sequence")}|{m.GetProperty("role")}|{m.GetProperty("origin")}"
            : "";

    private async Task<T> InDatabaseAsync<T>(Func<PlatformDbContext, Task<T>> read)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.AddTestStepUpEvidence();
        services.AddPersistence(_connectionString!);
        services.AddScoped<ICurrentUser, TestCurrentUser>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<PlatformDbContext>());
    }

    private Task<int> InDatabaseAsync(Func<PlatformDbContext, Task> act) => InDatabaseAsync(async db =>
    {
        await act(db);
        return 0;
    });
}

// A review repository whose every call throws an exception that is not a DomainException, as a database fault would.
public class FailingReviewRepository : DispatchProxy
{
    internal static IReviewRepository Create() => DispatchProxy.Create<IReviewRepository, FailingReviewRepository>();

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw new InvalidOperationException("The review tables can't be read.");
}
