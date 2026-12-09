using System.Net;
using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Hosts.Agents;
using ClaimedTurn = Decasoft.DevOpsPlatform.Hosts.Agents.ClaimedTurn;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>The Agents host's turn (docs/23 §6.2) against a scripted Web host and a scripted model.</summary>
[TestClass]
public sealed class AgentTurnRunnerTests
{
    private const string Typed = "UserTyped";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EachMessageIsReservedAndCompletedInOrderEachToolCallGoesToTheWebHostAndTheTurnFinishes()
    {
        var web = new ScriptedWebHost();
        var model = new ScriptedModel(async sink =>
        {
            await sink.OnMessageAsync(Message("""[{"type":"tool_use","id":"toolu_01A","name":"projects_list_mine_v1","input":{}}]"""), CancellationToken.None);
            var tool = await sink.CallToolAsync("toolu_01A", CancellationToken.None);
            Assert.AreEqual("""{"projects":[]}""", tool.Content);
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"You have no project yet."}]"""), CancellationToken.None);
            return ModelTurnEnding.Completed;
        });

        await Runner(web, model).RunAsync(Turn(attempt: 1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual(
            "reserve 1/1 after 1,complete 1/1,tool-calls toolu_01A,reserve 2/1 after 2,complete 2/1,finish Completed",
            string.Join(',', web.Calls));
        Assert.AreEqual("Hi.", model.Prompt?[(model.Prompt.LastIndexOf('\n') + 1)..]);
    }

    [TestMethod]
    public async Task AResumedTurnContinuesAfterTheModelCallsItCompletedUnderItsOwnAttempt()
    {
        var web = new ScriptedWebHost();
        var model = new ScriptedModel(async sink =>
        {
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"Done."}]"""), CancellationToken.None);
            return ModelTurnEnding.Completed;
        });
        var turn = Turn(
            attempt: 2,
            Context(1, Typed, "List my projects."),
            Context(2, "ModelResponse", """[{"type":"tool_use","id":"toolu_01A","name":"projects_list_mine_v1","input":{}}]"""),
            Context(3, "ToolResults", """[{"type":"tool_result","tool_use_id":"toolu_01A","content":"{}"}]"""));

        await Runner(web, model).RunAsync(turn, TestContext.CancellationToken);

        Assert.AreEqual("reserve 2/2 after 3,complete 2/2,finish Completed", string.Join(',', web.Calls), "DOP-208 item 15: call 1 is done; the new owner's calls are attempt 2.");
        Assert.Contains("was interrupted and is resumed now", model.Prompt!);
    }

    [TestMethod]
    public async Task AModelCallPastTheLimitEndsTheTurnAsFailedWithTheLimitCode()
    {
        var web = new ScriptedWebHost { RefuseReserve = (HttpStatusCode.BadRequest, AgentErrors.LimitRefused) };
        var model = new ScriptedModel(async sink =>
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"x"}]"""), CancellationToken.None) ? ModelTurnEnding.Completed : ModelTurnEnding.Failed);

        await Runner(web, model).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual($"reserve 1/1 after 1,finish Failed {AgentErrors.LimitRefused}", string.Join(',', web.Calls));
    }

    [TestMethod]
    public async Task AWithheldReplyLeavesTheTurnToTheWebHostThatEndedIt()
    {
        var web = new ScriptedWebHost { Withhold = true };
        var model = new ScriptedModel(async sink =>
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"x"}]"""), CancellationToken.None) ? ModelTurnEnding.Completed : ModelTurnEnding.Failed);

        await Runner(web, model).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 1,complete 1/1", string.Join(',', web.Calls));
    }

    [TestMethod]
    [DataRow(ModelTurnEnding.Completed, "Completed", null)]
    [DataRow(ModelTurnEnding.Refused, "Refused", null)]
    [DataRow(ModelTurnEnding.TooLong, "Failed", AgentErrors.ReplyTooLong)]
    [DataRow(ModelTurnEnding.Busy, "Failed", AgentErrors.Busy)]
    [DataRow(ModelTurnEnding.CredentialRejected, "Failed", AgentErrors.CredentialRejected)]
    [DataRow(ModelTurnEnding.Failed, "Failed", AgentErrors.ModelFailed)]
    public void HowTheModelEndedBecomesTheTurnsOutcome(ModelTurnEnding ending, string outcome, string? code) =>
        Assert.AreEqual(new TurnOutcome(outcome, code), AgentTurnRunner.Outcome(new AgentTurnRunner.TurnState(1, 0), ending, deadlinePassed: false, hostStopping: false));

    [TestMethod]
    public void AStopTheDeadlineALostLeaseAndAShutdownEachEndTheTurnTheirOwnWay()
    {
        Assert.AreEqual(new TurnOutcome("Cancelled", null), AgentTurnRunner.Outcome(new AgentTurnRunner.TurnState(1, 0) { CancelRequested = true }, null, false, false));
        Assert.AreEqual(new TurnOutcome("TimedOut", null), AgentTurnRunner.Outcome(new AgentTurnRunner.TurnState(1, 0), null, deadlinePassed: true, hostStopping: false));
        Assert.IsNull(AgentTurnRunner.Outcome(new AgentTurnRunner.TurnState(1, 0) { LeaseLost = true }, ModelTurnEnding.Completed, false, false), "Another claim resumes it.");
        Assert.IsNull(AgentTurnRunner.Outcome(new AgentTurnRunner.TurnState(1, 0), null, deadlinePassed: false, hostStopping: true), "A shutdown is no failure (invariant 17).");
    }

    [TestMethod]
    public async Task StopReachesTheModelThroughTheHeartbeatAndTheTurnFinishesAsCancelled()
    {
        var web = new ScriptedWebHost { CancelRequested = true };
        var model = new ScriptedModel(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ModelTurnEnding.Completed;
        });

        await Runner(web, model, renewAfter: TimeSpan.FromMilliseconds(20)).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 1,heartbeat,finish Cancelled", string.Join(',', web.Calls));
    }

    [TestMethod]
    public async Task TheFirstModelCallIsReservedBeforeTheModelRunsAndItsMaxTokensReachTheModel()
    {
        var web = new ScriptedWebHost();
        var model = new ScriptedModel(async sink =>
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"Hi."}]"""), CancellationToken.None) ? ModelTurnEnding.Completed : ModelTurnEnding.Failed);

        model.Web = web;
        await Runner(web, model).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 1|8000", $"{model.CallsBeforeRun}|{model.MaxOutputTokens}");
        Assert.AreEqual("reserve 1/1 after 1,complete 1/1,finish Completed", string.Join(',', web.Calls));
    }

    [TestMethod]
    public async Task AStopSeenAtReserveFinishesTheTurnAsCancelledWithoutRunningTheModel()
    {
        var web = new ScriptedWebHost { RefuseReserve = (HttpStatusCode.Conflict, AgentErrors.StopRequested) };
        var model = new ScriptedModel(async sink =>
            await sink.OnMessageAsync(Message("""[{"type":"text","text":"x"}]"""), CancellationToken.None) ? ModelTurnEnding.Completed : ModelTurnEnding.Failed);

        await Runner(web, model).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 1,finish Cancelled", string.Join(',', web.Calls));
        Assert.IsNull(model.Prompt, "The model never ran.");
    }

    [TestMethod]
    public async Task StopIsHeardWithinSecondsNotAtTheLeaseRenewal()
    {
        var web = new ScriptedWebHost { CancelRequested = true };
        var model = new ScriptedModel(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ModelTurnEnding.Completed;
        });
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var running = Runner(web, model, time: time).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken);

        for (var second = 0; second < 15 && !running.IsCompleted; second++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(30), TestContext.CancellationToken);
            time.Advance(TimeSpan.FromSeconds(1));
        }

        await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreEqual("reserve 1/1 after 1,heartbeat,finish Cancelled", string.Join(',', web.Calls), "Stop asked before the lease's renewal time (5 min here) is heard in seconds.");
    }

    [TestMethod]
    public async Task ACredentialThatFailsDuringTheTurnNeverStopsTheWorker()
    {
        var web = new ScriptedWebHost();
        var model = new ScriptedModel(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return ModelTurnEnding.Completed;
        });
        var token = new FixedToken { FailAfter = 1 };

        await Runner(web, model, TimeSpan.FromMilliseconds(20), token: token).RunAsync(Turn(1, Context(1, Typed, "Hi.")), TestContext.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 1", string.Join(',', web.Calls), "Three failed heartbeats: the lease decides the turn, and no write follows.");
    }

    [TestMethod]
    public void ThePromptVersionIsTheSha256OfTheEngineThePromptAndTheToolsAndChangesWithAny()
    {
        var tools = new AgentToolCatalog(AgentToolServices.Catalog).Definitions;
        var stamp = new AgentPromptStamp(new ScriptedModel(_ => Task.FromResult(ModelTurnEnding.Completed)), "prompt", tools);

        Assert.IsTrue(AgentPromptVersion.IsPromptVersion(stamp.Version));
        Assert.AreEqual(stamp.Version, new AgentPromptStamp(new ScriptedModel(_ => Task.FromResult(ModelTurnEnding.Completed)), "prompt", tools).Version);
        Assert.AreNotEqual(stamp.Version, new AgentPromptStamp(new ScriptedModel(_ => Task.FromResult(ModelTurnEnding.Completed)) { Settings = """{"outputStyle":"Explanatory"}""" }, "prompt", tools).Version);
        Assert.AreNotEqual(stamp.Version, new AgentPromptStamp(new ScriptedModel(_ => Task.FromResult(ModelTurnEnding.Completed)), "prompt v2", tools).Version);
        Assert.AreNotEqual(stamp.Version, new AgentPromptStamp(new ScriptedModel(_ => Task.FromResult(ModelTurnEnding.Completed)), "prompt", tools.Skip(1).ToList()).Version);
    }

    [TestMethod]
    public void TheTurnsPromptHoldsTheConversationsWordsNotItsToolResults()
    {
        var start = TurnPrompt.Build(
        [
            Context(1, Typed, "List my projects."),
            Context(2, "ModelResponse", """[{"type":"tool_use","id":"t1","name":"projects_list_mine_v1","input":{}}]"""),
            Context(3, "ToolResults", """[{"type":"tool_result","tool_use_id":"t1","content":"{\"secret-ish\":\"tool data\"}"}]"""),
            Context(4, "ModelResponse", """[{"type":"text","text":"You have billing."}]"""),
            Context(5, Typed, "And its environments?"),
        ], olderMessages: true);

        Assert.AreEqual(
            "The conversation so far, oldest first. Tool results are not repeated: call the tools again for any data you need.\n[Older messages are left out.]\n"
            + "Person: List my projects.\nAssistant: (used projects_list_mine_v1)\nAssistant: You have billing.\n\nThe person's new message:\nAnd its environments?",
            start.Prompt.ReplaceLineEndings("\n"));
        Assert.AreEqual("1|5", $"{start.FirstSequence}|{start.LastSequence}");
    }

    [TestMethod]
    public async Task AReviewTurnRunsItsRoleOnTheClaimsInputAndCompletesWithTheStructuredOutputWhichEndsTheTurn()
    {
        var web = new ScriptedWebHost();
        var reviewer = new ScriptedReviewer(new ReviewModelResult(
            ModelTurnEnding.Completed, JsonDocument.Parse("""{"findings":[],"disputes":[]}""").RootElement.Clone(), JsonDocument.Parse("""{"output_tokens":40}""").RootElement.Clone(), "claude-opus-5-5"));

        await Runner(web, new ScriptedModel(_ => throw new AssertFailedException("A review turn never runs the chat engine.")), reviewer: reviewer)
            .RunAsync(ReviewTurn("Requester2", """{"draft":{}}""", null), TestContext.CancellationToken);

        Assert.AreEqual("reserve 1/1 after 0,complete 1/1", string.Join(',', web.Calls), "The Web host ends a review turn with its complete; the runner sends no finish.");
        Assert.AreEqual($"{ReviewerRole.Requester2}|{{\"draft\":{{}}}}|8000", $"{reviewer.Input?.Role}|{reviewer.Input?.InputJson}|{reviewer.Input?.MaxOutputTokens}");
        Assert.AreEqual("""{"findings":[],"disputes":[]}""", web.CompletedContent);
    }

    [TestMethod]
    public async Task AReviewTurnWhoseInputCouldNotBeBuiltFailsWithTheClaimsCodeWithoutRunningTheModel()
    {
        var web = new ScriptedWebHost();
        var reviewer = new ScriptedReviewer(new ReviewModelResult(ModelTurnEnding.Completed, null, null, null));

        await Runner(web, new ScriptedModel(_ => throw new AssertFailedException("never")), reviewer: reviewer)
            .RunAsync(ReviewTurn("Requester1", null, ReviewErrorCodes.InputTooLarge), TestContext.CancellationToken);

        Assert.AreEqual($"finish Failed {ReviewErrorCodes.InputTooLarge}", string.Join(',', web.Calls));
        Assert.IsNull(reviewer.Input);
    }

    [TestMethod]
    [DataRow(ModelTurnEnding.Failed, ReviewErrorCodes.OutputMissing, DisplayName = "no usable structured_output")]
    [DataRow(ModelTurnEnding.Completed, ReviewErrorCodes.OutputMissing, DisplayName = "completed with no output")]
    [DataRow(ModelTurnEnding.Busy, AgentErrors.Busy, DisplayName = "busy")]
    [DataRow(ModelTurnEnding.CredentialRejected, AgentErrors.CredentialRejected, DisplayName = "sign-in refused")]
    public async Task AReviewerWithNoOutputFailsTheStepWithItsCode(ModelTurnEnding ending, string code)
    {
        var web = new ScriptedWebHost();

        await Runner(web, new ScriptedModel(_ => throw new AssertFailedException("never")), reviewer: new ScriptedReviewer(new ReviewModelResult(ending, null, null, null)))
            .RunAsync(ReviewTurn("Requester1", """{"draft":{}}""", null), TestContext.CancellationToken);

        Assert.AreEqual($"reserve 1/1 after 0,finish Failed {code}", string.Join(',', web.Calls));
    }

    private static AgentTurnRunner Runner(ScriptedWebHost web, IAgentModel model, TimeSpan? renewAfter = null, TimeProvider? time = null, IInternalApiToken? token = null, IReviewModel? reviewer = null) =>
        new(
            new InternalAgentApiClient(new HttpClient(web) { BaseAddress = new Uri("https://web.test/") }, token ?? new FixedToken()),
            model,
            reviewer ?? new ScriptedReviewer(new ReviewModelResult(ModelTurnEnding.Failed, null, null, null)),
            Options.Create(new AgentLimits { LeaseRenewAfter = renewAfter ?? TimeSpan.FromMinutes(5) }),
            time ?? TimeProvider.System,
            NullLogger<AgentTurnRunner>.Instance);

    private static ClaimedTurn Turn(int attempt, params ContextMessage[] messages) =>
        new(7, 3, Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(3), DateTimeOffset.UtcNow.AddMinutes(4), attempt, "ticket", messages, OlderMessages: false);

    private static ContextMessage Context(int sequence, string origin, string text) =>
        new(sequence, origin is Typed or "ToolResults" ? "User" : "Assistant", origin, origin == Typed ? JsonSerializer.Serialize(new[] { new { type = "text", text } }) : text);

    private static ModelMessage Message(string content) => new(JsonDocument.Parse(content).RootElement.Clone(), null, "end_turn", "claude-opus-5-5");

    private static ClaimedTurn ReviewTurn(string role, string? input, string? inputError) =>
        new(7, 3, Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(3), DateTimeOffset.UtcNow.AddMinutes(4), 1, "ticket", [], OlderMessages: false, "Review", role, input, inputError);

    private sealed class ScriptedReviewer(ReviewModelResult result) : IReviewModel
    {
        public ReviewModelInput? Input { get; private set; }

        public string SettingsJson => "{}";

        public Task<ReviewModelResult> RunReviewAsync(ReviewModelInput input, CancellationToken cancellationToken)
        {
            Input = input;
            return Task.FromResult(result);
        }
    }

    private sealed class FixedToken : IInternalApiToken
    {
        private int _calls;

        /// <summary>After this many tokens, Azure CLI's sign-in is gone.</summary>
        public int FailAfter { get; init; } = int.MaxValue;

        public ValueTask<string> GetAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) > FailAfter)
            {
                throw new global::Azure.Identity.CredentialUnavailableException("Azure CLI is not signed in.");
            }

            return ValueTask.FromResult("layer-1");
        }
    }

    private sealed class ScriptedModel(Func<IModelTurnSink, CancellationToken, Task<ModelTurnEnding>> script) : IAgentModel
    {
        public ScriptedModel(Func<IModelTurnSink, Task<ModelTurnEnding>> script)
            : this((sink, _) => script(sink))
        {
        }

        public string? Prompt { get; private set; }

        public int? MaxOutputTokens { get; private set; }

        public string? CallsBeforeRun { get; set; }

        public ScriptedWebHost? Web { get; set; }

        public string Settings { get; init; } = """{"outputStyle":"Concise"}""";

        public string SettingsJson => Settings;

        public Task<ModelTurnEnding> RunTurnAsync(ModelTurnInput input, IModelTurnSink sink, CancellationToken cancellationToken)
        {
            Prompt = input.Prompt;
            MaxOutputTokens = input.MaxOutputTokens;
            CallsBeforeRun = Web is null ? null : string.Join(',', Web.Calls);
            return script(sink, cancellationToken);
        }
    }

    private sealed class ScriptedWebHost : HttpMessageHandler
    {
        private int _sequence = 1;

        public List<string> Calls { get; } = [];

        public (HttpStatusCode Status, string Code)? RefuseReserve { get; init; }

        public bool Withhold { get; init; }

        public bool CancelRequested { get; init; }

        public string? CompletedContent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.AreEqual("Bearer layer-1", request.Headers.Authorization?.ToString());
            Assert.AreEqual("ticket", request.Headers.GetValues("Agent-Ticket").Single());
            var path = request.RequestUri!.AbsolutePath.Replace("/internal/v1/agent/turns/7/", string.Empty, StringComparison.Ordinal);
            JsonElement? body = request.Content is null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement;
            var parts = path.Split('/');
            if (parts[0] == "model-calls" && parts[3] == "complete")
            {
                CompletedContent = body?.GetProperty("content").GetRawText();
            }

            lock (Calls)
            {
                Calls.Add(parts[0] switch
                {
                    "model-calls" => $"{parts[3]} {parts[1]}/{parts[2]}{(parts[3] == "reserve" ? $" after {body?.GetProperty("afterSequence")}" : string.Empty)}",
                    "tool-calls" => $"tool-calls {parts[1]}",
                    "finish" => $"finish {body?.GetProperty("outcome")}{(body?.GetProperty("errorCode").GetString() is { } code ? " " + code : string.Empty)}",
                    _ => parts[0],
                });
            }

            return parts[0] switch
            {
                "model-calls" when parts[3] == "reserve" && RefuseReserve is { } refusal => Json(new { code = refusal.Code }, refusal.Status),
                "model-calls" when parts[3] == "reserve" => Json(new { maxTokens = 8000, systemNoticeCode = (string?)null, messages = Array.Empty<object>(), moreMessages = false }),
                "model-calls" => Json(new { sequence = ++_sequence, withheld = Withhold, code = Withhold ? AgentErrors.OutputWithheld : null }),
                "tool-calls" => Json(new { content = """{"projects":[]}""", isError = false }),
                "heartbeat" => Json(new { renewed = true, cancelRequested = CancelRequested }),
                "finish" => Json(new { status = body?.GetProperty("outcome").GetString(), errorCode = (string?)null }),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        }

        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }
}
