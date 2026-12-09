using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>The Claude CLI adapter against the scripted harness: no real CLI and no call to Claude.</summary>
[TestClass]
public sealed class ClaudeCliModelTests
{
    private const string Canary = "sk-ant-oat01-dopcanary7Q2Z9X4K8M3W5R1T";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task EachMessageReachesTheSinkWholeAndAToolCallCarriesTheIdOfItsStoredToolUse()
    {
        var sessions = new McpSessions();
        ToolOutcome? mcpAnswer = null;
        var claude = new ScriptedClaude(sessions, async run =>
        {
            run.Emit(StreamLines.Init());
            run.Emit(StreamLines.ToolUses("msg_1", ("toolu_01A", "projects_list_mine_v1", "{}")));
            mcpAnswer = await run.CallToolAsync("projects_list_mine_v1", "{}");
            run.Emit(StreamLines.Text("msg_2", "You have two projects: billing and platform."));
            run.Emit(StreamLines.Result());
        });
        var sink = new RecordingSink();

        var ending = await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("List my projects."), sink, TestContext.CancellationToken);

        Assert.AreEqual(ModelTurnEnding.Completed, ending);
        Assert.HasCount(2, sink.Messages);
        Assert.AreEqual(
            """[{"type":"tool_use","id":"toolu_01A","name":"projects_list_mine_v1","input":{}}]|tool_use|claude-opus-5-5""",
            $"{sink.Messages[0].Content.GetRawText()}|{sink.Messages[0].StopReason}|{sink.Messages[0].ServedModel}");
        Assert.AreEqual("""[{"type":"text","text":"You have two projects: billing and platform."}]|end_turn""", $"{sink.Messages[1].Content.GetRawText()}|{sink.Messages[1].StopReason}");
        Assert.AreEqual("""{"input_tokens":120,"cache_read_input_tokens":80,"output_tokens":9}""", sink.Messages[1].Usage?.GetRawText());
        Assert.AreEqual("toolu_01A", string.Join(',', sink.ToolUseIds));
        Assert.AreEqual("""{"for":"toolu_01A"}|False""", $"{mcpAnswer?.Content}|{mcpAnswer?.IsError}");
        Assert.AreEqual(0, sessions.Count, "The session's MCP token is closed with the turn.");
    }

    [TestMethod]
    public async Task TheSessionRunsWithTheConciseStyleInAnEmptyFolderDeletedAfterwards()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Text("msg_1", "Hi."));
            run.Emit(StreamLines.Result());
            return Task.CompletedTask;
        });

        await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Hello."), new RecordingSink(), TestContext.CancellationToken);

        var run = claude.Run!;
        Assert.AreEqual(ClaudeCliSettings.SettingsJson(), run.SettingsSeen);
        Assert.Contains("\"outputStyle\":\"Concise\"", run.SettingsSeen!);
        Assert.IsFalse(Directory.Exists(run.Start.WorkingDirectory), "The session folder is deleted with the turn.");
        Assert.AreEqual(ClaudeCliSettings.UserMessageLine("Hello."), run.Input.ToString()!.TrimEnd());
    }

    [TestMethod]
    public async Task TwoIdenticalCallsInOneMessageTakeTwoIds()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, async run =>
        {
            const string Input = """{"projectKey":"billing","environment":"dev","typeFilter":null,"nameContains":null,"pageToken":null}""";
            run.Emit(StreamLines.ToolUses("msg_1", ("toolu_01A", "inventory_list_resources_v1", Input), ("toolu_01B", "inventory_list_resources_v1", Input)));
            await Task.WhenAll(run.CallToolAsync("inventory_list_resources_v1", Input), run.CallToolAsync("inventory_list_resources_v1", Input));
            run.Emit(StreamLines.Text("msg_2", "Done."));
            run.Emit(StreamLines.Result());
        });
        var sink = new RecordingSink();

        await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("List billing dev twice."), sink, TestContext.CancellationToken);

        Assert.AreEqual("toolu_01A,toolu_01B", string.Join(',', sink.ToolUseIds.Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public async Task AToolCallThatMatchesNoStoredToolUseIsAnsweredAsAnErrorWithoutReachingTheWebHost()
    {
        var sessions = new McpSessions();
        ToolOutcome? answer = null;
        var claude = new ScriptedClaude(sessions, async run =>
        {
            run.Emit(StreamLines.ToolUses("msg_1", ("toolu_01A", "projects_list_mine_v1", "{}")));
            answer = await run.CallToolAsync("blueprints_list_v1", "{}");
            run.Emit(StreamLines.Result());
        });
        var sink = new RecordingSink();
        var model = Model(claude, sessions, matchWait: TimeSpan.FromMilliseconds(200));

        await model.RunTurnAsync(new ModelTurnInput("Go."), sink, TestContext.CancellationToken);

        Assert.IsEmpty(sink.ToolUseIds);
        Assert.IsTrue(answer?.IsError);
        Assert.Contains("agent.tool_call.unknown_tool_use", answer!.Content);
    }

    [TestMethod]
    public async Task AMessageTheSinkRefusesStopsTheCli()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, async run =>
        {
            run.Emit(StreamLines.Text("msg_1", "First."));
            await run.UntilKilled;
        });

        var ending = await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink { Accept = false }, TestContext.CancellationToken);

        Assert.AreEqual(ModelTurnEnding.Failed, ending);
        Assert.IsTrue(claude.Run!.Killed);
    }

    [TestMethod]
    public async Task ASinkThatThrowsLeavesNoCliRunningAndDeletesTheFolderOnlyAfterTheCliExited()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, async run =>
        {
            run.Emit(StreamLines.Text("msg_1", "First."));
            await run.UntilKilled;
        });

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new ThrowingSink(), TestContext.CancellationToken));

        var run = claude.Run!;
        Assert.AreEqual("True|True|True|False", $"{run.Killed}|{run.WaitedAfterKill}|{run.FolderExistedWhenWaited}|{Directory.Exists(run.Start.WorkingDirectory)}");
    }

    [TestMethod]
    public async Task ARefusedMessageWaitsForTheKilledCliBeforeTheFolderGoes()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, async run =>
        {
            run.Emit(StreamLines.Text("msg_1", "First."));
            await run.UntilKilled;
        });

        await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink { Accept = false }, TestContext.CancellationToken);

        var run = claude.Run!;
        Assert.AreEqual("True|True|True|False", $"{run.Killed}|{run.WaitedAfterKill}|{run.FolderExistedWhenWaited}|{Directory.Exists(run.Start.WorkingDirectory)}");
    }

    [TestMethod]
    public async Task AnAssistantFrameWithoutItsStreamEventsFailsTheTurnInsteadOfLosingTheMessage()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init(), StreamLines.Unstreamed("msg_9", "A reply from the non-streaming fallback."), StreamLines.Result());
            return Task.CompletedTask;
        });
        var sink = new RecordingSink();

        var ending = await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), sink, TestContext.CancellationToken);

        Assert.AreEqual($"{ModelTurnEnding.Failed}|0", $"{ending}|{sink.Messages.Count}");
    }

    [TestMethod]
    [DataRow("authentication_failed", 401, "Invalid API key · Please run /login", ModelTurnEnding.CredentialRejected, DisplayName = "Refused sign-in")]
    [DataRow("rate_limit", 429, "Claude usage limit reached", ModelTurnEnding.Busy, DisplayName = "Usage limit")]
    public async Task TheClisSyntheticErrorMessageIsClassifiedNotTakenForALostReply(string error, int status, string text, ModelTurnEnding expected)
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init(), StreamLines.ApiError(status), StreamLines.SyntheticError(error, text), StreamLines.Result(isError: true, "error_during_execution", text));
            return Task.CompletedTask;
        });

        Assert.AreEqual(expected, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AReplyCutAtItsOutputLimitThenTheClisErrorFrameIsTooLong()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Text("msg_1", "A long answer that stops", "max_tokens"));
            run.Emit(StreamLines.SyntheticError("max_output_tokens", "Claude's response exceeded the output token maximum."));
            run.Emit(StreamLines.Result(isError: true, "error_during_execution", "Claude's response exceeded the output token maximum."));
            return Task.CompletedTask;
        });

        Assert.AreEqual(ModelTurnEnding.TooLong, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task ARequestTheCliRetriedAndThatThenSucceededCompletesTheTurn()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init(), StreamLines.ApiRetry(529, "overloaded"));
            run.Emit(StreamLines.Text("msg_1", "Hello."));
            run.Emit(StreamLines.Result());
            return Task.CompletedTask;
        });
        var sink = new RecordingSink();

        var ending = await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), sink, TestContext.CancellationToken);

        Assert.AreEqual($"{ModelTurnEnding.Completed}|1", $"{ending}|{sink.Messages.Count}");
    }

    [TestMethod]
    [DataRow(529, "overloaded", ModelTurnEnding.Busy, DisplayName = "529 overloaded")]
    [DataRow(500, "server_error", ModelTurnEnding.Failed, DisplayName = "500")]
    public async Task AServerErrorThatEndsTheTurnAfterItsRetriesIsClassifiedByTheirStatus(int status, string category, ModelTurnEnding expected)
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init(), StreamLines.ApiRetry(status, category), StreamLines.ApiRetry(status, category));
            run.Emit(StreamLines.SyntheticError("server_error", "API Error"), StreamLines.Result(isError: true, "success", "API Error"));
            return Task.CompletedTask;
        });

        Assert.AreEqual(expected, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task ASuccessfulResultWithNoReplyFailsTheTurn()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init(), StreamLines.Result());
            return Task.CompletedTask;
        });

        Assert.AreEqual(ModelTurnEnding.Failed, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task TheReservedMaxTokensReachTheCli()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Text("msg_1", "Hi."));
            run.Emit(StreamLines.Result());
            return Task.CompletedTask;
        });

        await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go.", MaxOutputTokens: 6_000), new RecordingSink(), TestContext.CancellationToken);

        Assert.AreEqual("6000", claude.Run!.Start.Environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"]);
    }

    [TestMethod]
    public async Task CancellingTheTurnKillsTheCli()
    {
        var sessions = new McpSessions();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init());
            started.TrySetResult();
            return run.UntilKilled;
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var running = Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), stop.Token);
        await started.Task.WaitAsync(TestContext.CancellationToken);

        await stop.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => running);

        Assert.IsTrue(claude.Run!.Killed);
        Assert.AreEqual(0, sessions.Count);
    }

    [TestMethod]
    [DataRow("refusal", "", 0, false, ModelTurnEnding.Refused, DisplayName = "stop_reason refusal")]
    [DataRow("max_tokens", "", 0, false, ModelTurnEnding.TooLong, DisplayName = "stop_reason max_tokens")]
    [DataRow("end_turn", "Not logged in · Please run /login", 0, true, ModelTurnEnding.CredentialRejected, DisplayName = "Not signed in")]
    [DataRow("end_turn", "API Error", 401, true, ModelTurnEnding.CredentialRejected, DisplayName = "401")]
    [DataRow("end_turn", "API Error", 429, true, ModelTurnEnding.Busy, DisplayName = "429")]
    [DataRow("end_turn", "Claude usage limit reached", 0, true, ModelTurnEnding.Busy, DisplayName = "Usage limit")]
    [DataRow("end_turn", "API Error", 529, true, ModelTurnEnding.Busy, DisplayName = "529 overloaded")]
    [DataRow("end_turn", "Something else", 500, true, ModelTurnEnding.Failed, DisplayName = "Other error")]
    public async Task HowTheTurnEndedIsReadFromTheStream(string stopReason, string resultText, int status, bool isError, ModelTurnEnding expected)
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            if (status != 0)
            {
                run.Emit(StreamLines.ApiError(status));
            }
            else
            {
                run.Emit(StreamLines.Text("msg_1", "Partial.", stopReason));
            }

            run.Emit(StreamLines.Result(isError, isError ? "error_during_execution" : "success", resultText));
            return Task.CompletedTask;
        });

        Assert.AreEqual(expected, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task AStreamThatEndsWithoutAResultFailsTheTurn()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Init());
            return Task.CompletedTask;
        });

        Assert.AreEqual(ModelTurnEnding.Failed, await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken));
    }

    [TestMethod]
    public async Task TheSubscriptionTokenReachesOnlyTheCliAndNeverALogLine()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Errors = new StringReader($"OAuth token {Canary} has expired");
            run.Emit(StreamLines.Init(), StreamLines.Result(isError: true, "error_during_execution", $"Invalid bearer token {Canary}"));
            return Task.CompletedTask;
        });
        var logs = new FormattingLogger();
        var model = Model(claude, sessions, new ClaudeCredentialOptions { Kind = ClaudeCredentialKind.ClaudeCliToken, Secret = Canary }, logger: logs);

        var ending = await model.RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken);

        Assert.AreEqual(ModelTurnEnding.CredentialRejected, ending);
        Assert.AreEqual(Canary, claude.Run!.Start.Environment["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.IsNotEmpty(logs.Lines);
        Assert.IsFalse(logs.Lines.Any(line => line.Contains(Canary, StringComparison.Ordinal)), string.Join(Environment.NewLine, logs.Lines));
    }

    [TestMethod]
    public async Task UnderTheLocalSignInNoTokenReachesTheCli()
    {
        var sessions = new McpSessions();
        var claude = new ScriptedClaude(sessions, run =>
        {
            run.Emit(StreamLines.Result());
            return Task.CompletedTask;
        });

        await Model(claude, sessions).RunTurnAsync(new ModelTurnInput("Go."), new RecordingSink(), TestContext.CancellationToken);

        Assert.IsFalse(claude.Run!.Start.Environment.ContainsKey("CLAUDE_CODE_OAUTH_TOKEN"));
        Assert.IsFalse(claude.Run.Start.Environment.Keys.Any(k => k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(64, claude.Run.Start.Environment[ClaudeCliSettings.McpTokenVariable]!.Length, "A 256-bit session token, hex.");
    }

    [TestMethod]
    public void TheEnginesSettingsNameTheCliModelEffortAndOutputStyle()
    {
        var settings = JsonDocument.Parse(Model(new ScriptedClaude(new McpSessions(), _ => Task.CompletedTask), new McpSessions()).SettingsJson).RootElement;

        Assert.AreEqual(
            "ClaudeCli|claude-opus-5-5|medium|Concise",
            $"{settings.GetProperty("engine")}|{settings.GetProperty("model")}|{settings.GetProperty("effort")}|{settings.GetProperty("settings").GetProperty("outputStyle")}");
    }

    private static ClaudeCliModel Model(
        ScriptedClaude claude, McpSessions sessions, ClaudeCredentialOptions? credential = null, TimeSpan? matchWait = null, ILogger<ClaudeCliModel>? logger = null) =>
        new(
            Options.Create(new ClaudeCliOptions { ExecutablePath = @"C:\fake\claude.exe" }),
            Options.Create(credential ?? new ClaudeCredentialOptions()),
            claude,
            sessions,
            new McpEndpointAddress { Endpoint = new Uri("http://127.0.0.1:50123/mcp") },
            TimeProvider.System,
            logger ?? new FormattingLogger())
        {
            ToolCallMatchWait = matchWait ?? TimeSpan.FromSeconds(5),
        };

    private sealed class ThrowingSink : IModelTurnSink
    {
        public Task<bool> OnMessageAsync(ModelMessage message, CancellationToken cancellationToken) => throw new InvalidOperationException("The sink failed.");

        public Task<ToolOutcome> CallToolAsync(string toolUseId, CancellationToken cancellationToken) => throw new InvalidOperationException("The sink failed.");
    }

    private sealed class FormattingLogger : ILogger<ClaudeCliModel>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add($"{formatter(state, exception)} {exception}");
            }
        }
    }
}
