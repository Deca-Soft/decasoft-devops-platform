using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>
/// A reviewer step through the Claude CLI's <c>--json-schema</c> (docs/23 §4.4), against recorded result JSON shaped as the CLI
/// documents it (https://code.claude.com/docs/en/headless.md, "Get structured output"): no real CLI and no call to Claude.
/// </summary>
[TestClass]
public sealed class ClaudeCliReviewerTests
{
    private static readonly string[] MustBeDenied = ["Bash", "Read", "Write", "Edit", "WebFetch", "WebSearch", "Glob", "Grep", "Agent"];

    private const string Input = """{"requesterWords":[{"sequence":1,"text":"A storage account billing01."}],"draft":{}}""";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TheStructuredOutputIsReturnedUnwrappedWithItsUsageAndServedModel()
    {
        var claude = Cli(Result(structuredOutput: """{"findings":[],"disputes":[]}"""));

        var result = await Reviewer(claude).RunReviewAsync(new ReviewModelInput(ReviewerRole.Requester1, Input, 4_000), TestContext.CancellationToken);

        Assert.AreEqual(ModelTurnEnding.Completed, result.Ending);
        Assert.AreEqual("""{"findings":[],"disputes":[]}""", result.Output?.GetRawText());
        Assert.AreEqual("""{"input_tokens":900,"output_tokens":40,"cache_read_input_tokens":10,"cache_creation_input_tokens":0}""", result.Usage?.GetRawText());
        Assert.AreEqual("claude-opus-5-5", result.ServedModel);
    }

    [TestMethod]
    public async Task TheReviewerRunsUnderItsRolesPromptWithTheSchemaInlineAndNoMcpServerOrBuiltInTool()
    {
        string? promptSeen = null;
        var claude = new ScriptedClaude(new McpSessions(), async run =>
        {
            promptSeen = await File.ReadAllTextAsync(Path.Combine(run.Start.WorkingDirectory, ClaudeCliSettings.SystemPromptFile));
            run.Emit(Result(structuredOutput: """{"findings":[],"disputes":[]}"""));
        });

        await Reviewer(claude).RunReviewAsync(new ReviewModelInput(ReviewerRole.Requester2, Input, 3_000), TestContext.CancellationToken);

        var run = claude.Run!;
        var arguments = run.Start.Arguments;
        Assert.AreEqual(ReviewerPrompts.SystemPrompt(ReviewerRole.Requester2), promptSeen);
        Assert.AreEqual("json", After(arguments, "--output-format"));
        Assert.AreEqual(ReviewOutputSchema.Json, After(arguments, "--json-schema"), "The schema goes inline; a file path is not documented.");
        Assert.Contains("--strict-mcp-config", arguments);
        Assert.DoesNotContain("--mcp-config", arguments);
        Assert.DoesNotContain("--tools", arguments, "Whether --tools \"\" also removes the schema's own tool is not documented.");
        var disallowed = After(arguments, "--disallowedTools").Split(',');
        Assert.IsTrue(MustBeDenied.All(disallowed.Contains), string.Join(',', disallowed));
        Assert.AreEqual(Input, run.Input.ToString()!.TrimEnd());
        Assert.AreEqual("3000", run.Start.Environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"]);
        Assert.IsFalse(run.Start.Environment.ContainsKey(ClaudeCliSettings.McpTokenVariable));
        Assert.IsFalse(Directory.Exists(run.Start.WorkingDirectory), "The session folder is deleted with the step.");
    }

    [TestMethod]
    [DataRow(true, "success", """{"findings":[],"disputes":[]}""", DisplayName = "is_error with an output")]
    [DataRow(false, "error_max_structured_output_retries", null, DisplayName = "the CLI gave up on the schema")]
    [DataRow(false, "success", null, DisplayName = "no structured_output")]
    [DataRow(false, "success", "[]", DisplayName = "an output that is not an object")]
    public async Task AResultWithNoUsableOutputFailsWithNoOutput(bool isError, string subtype, string? structuredOutput)
    {
        var claude = Cli(Result(structuredOutput, isError, subtype));

        var result = await Reviewer(claude).RunReviewAsync(new ReviewModelInput(ReviewerRole.Requester1, Input, 4_000), TestContext.CancellationToken);

        Assert.AreEqual($"{ModelTurnEnding.Failed}|True", $"{result.Ending}|{result.Output is null}");
    }

    [TestMethod]
    public async Task ACliThatEndsWithNoResultFailsWithNoOutput()
    {
        var claude = Cli("not json");

        var result = await Reviewer(claude).RunReviewAsync(new ReviewModelInput(ReviewerRole.Requester1, Input, 4_000), TestContext.CancellationToken);

        Assert.AreEqual($"{ModelTurnEnding.Failed}|True", $"{result.Ending}|{result.Output is null}");
    }

    [TestMethod]
    public async Task ARefusedSignInIsTheCredentialsFailureNotAMissingOutput()
    {
        var claude = Cli(Result(null, isError: true, result: "Not logged in · Please run /login"));

        var result = await Reviewer(claude).RunReviewAsync(new ReviewModelInput(ReviewerRole.Requester1, Input, 4_000), TestContext.CancellationToken);

        Assert.AreEqual(ModelTurnEnding.CredentialRejected, result.Ending);
    }

    private static ScriptedClaude Cli(string resultLine) =>
        new(new McpSessions(), run =>
        {
            run.Emit(resultLine);
            return Task.CompletedTask;
        });

    private static string After(IReadOnlyList<string> arguments, string name)
    {
        var at = arguments.ToList().IndexOf(name);
        Assert.IsGreaterThanOrEqualTo(0, at, $"{name} is passed.");
        return arguments[at + 1];
    }

    // The documented result object of --output-format json; structured_output holds the validated answer.
    private static string Result(string? structuredOutput, bool isError = false, string subtype = "success", string result = "") =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["type"] = "result",
            ["subtype"] = subtype,
            ["is_error"] = isError,
            ["duration_ms"] = 2100,
            ["num_turns"] = 2,
            ["result"] = result,
            ["session_id"] = "s1",
            ["total_cost_usd"] = 0.02,
            ["usage"] = new Dictionary<string, object> { ["input_tokens"] = 900, ["output_tokens"] = 40, ["cache_read_input_tokens"] = 10, ["cache_creation_input_tokens"] = 0, ["service_tier"] = "standard" },
            ["modelUsage"] = new Dictionary<string, object> { ["claude-opus-5-5"] = new { inputTokens = 900, outputTokens = 40, costUSD = 0.02 } },
            ["structured_output"] = structuredOutput is null ? null : JsonDocument.Parse(structuredOutput).RootElement.Clone(),
        }.Where(p => p.Key != "structured_output" || structuredOutput is not null).ToDictionary());

    private static ClaudeCliReviewer Reviewer(ScriptedClaude claude) =>
        new(
            Options.Create(new ClaudeCliOptions { ExecutablePath = @"C:\fake\claude.exe" }),
            Options.Create(new ClaudeCredentialOptions()),
            claude,
            TimeProvider.System,
            NullLogger<ClaudeCliReviewer>.Instance);
}
