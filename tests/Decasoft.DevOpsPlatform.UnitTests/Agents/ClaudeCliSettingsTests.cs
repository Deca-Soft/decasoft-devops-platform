using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.UnitTests.Agents;

/// <summary>What one CLI session runs with (docs/23 §8.2; the Concise output style of DOP-161 comment 10187).</summary>
[TestClass]
public sealed class ClaudeCliSettingsTests
{
    private const string Folder = @"D:\session";

    private static readonly string[] AlwaysOn = ["--print", "--strict-mcp-config", "--no-session-persistence", "--include-partial-messages", "--verbose"];

    [TestMethod]
    public void TheSessionSettingsCarryTheBuiltInConciseOutputStyle()
    {
        var settings = JsonNode.Parse(ClaudeCliSettings.SettingsJson())!.AsObject();

        Assert.AreEqual("Concise", (string?)settings["outputStyle"]);
        Assert.AreEqual("enableAllProjectMcpServers,includeCoAuthoredBy,outputStyle", string.Join(",", settings.Select(p => p.Key).Order(StringComparer.Ordinal)));
    }

    [TestMethod]
    public void TheCliRunsWithNoBuiltInToolNoOtherSettingsOrServersAndOnlyTheCatalogAllowed()
    {
        var arguments = ClaudeCliSettings.Arguments(Folder, new ClaudeCliOptions());

        Assert.AreEqual(string.Empty, After(arguments, "--tools"), "No Bash, file, web or other built-in tool.");
        Assert.AreEqual(string.Empty, After(arguments, "--setting-sources"), "No user, project or local settings.");
        Assert.AreEqual("mcp__devopsapp", After(arguments, "--allowedTools"));
        Assert.AreEqual("none", After(arguments, "--permission-prompts"), "Anything else that would ask is denied.");
        Assert.AreEqual(Path.Combine(Folder, "settings.json"), After(arguments, "--settings"));
        Assert.AreEqual(Path.Combine(Folder, "mcp.json"), After(arguments, "--mcp-config"));
        Assert.AreEqual(Path.Combine(Folder, "system-prompt.md"), After(arguments, "--system-prompt-file"));
        Assert.AreEqual("claude-opus-5-5|medium", $"{After(arguments, "--model")}|{After(arguments, "--effort")}");
        CollectionAssert.IsSubsetOf(AlwaysOn, arguments.ToList());
    }

    [TestMethod]
    public void AReviewerRunsWithExactlyTheseArgumentsEveryBuiltInToolDeniedByNameAndNoPermissionPrompt()
    {
        var arguments = ClaudeCliSettings.ReviewArguments(Folder, new ClaudeCliOptions());

        string[] expected =
        [
            "--print",
            "--output-format", "json",
            "--json-schema", ReviewOutputSchema.Json,
            "--no-session-persistence",
            "--setting-sources", string.Empty,
            "--settings", Path.Combine(Folder, "settings.json"),
            "--strict-mcp-config",
            "--disallowedTools",
            "Agent,Task,AskUserQuestion,Bash,BashOutput,KillShell,Edit,MultiEdit,Write,Read,NotebookEdit,NotebookRead,Glob,Grep,LS,LSP,WebFetch,WebSearch,"
                + "TodoWrite,Skill,SlashCommand,ToolSearch,ExitPlanMode,EnterPlanMode,PowerShell,Monitor,TaskOutput,TaskStop,SendMessage,EnterWorktree,ExitWorktree",
            "--permission-prompts", "none",
            "--system-prompt-file", Path.Combine(Folder, "system-prompt.md"),
            "--model", "claude-opus-5-5",
            "--effort", "medium",
        ];
        CollectionAssert.AreEqual(expected, arguments.ToList());
    }

    [TestMethod]
    [DataRow("--bare", DisplayName = "--bare ignores the subscription token")]
    [DataRow("--dangerously-skip-permissions")]
    [DataRow("--permission-mode")]
    [DataRow("--append-system-prompt")]
    [DataRow("--resume")]
    [DataRow("--continue")]
    public void TheCliIsNeverStartedWith(string flag) =>
        CollectionAssert.DoesNotContain(ClaudeCliSettings.Arguments(Folder, new ClaudeCliOptions()).ToList(), flag);

    [TestMethod]
    public void TheMcpConfigurationNamesTheTokenByItsVariableNeverItsValue()
    {
        var config = JsonNode.Parse(ClaudeCliSettings.McpConfigJson(new Uri("http://127.0.0.1:50123/mcp")))!;
        var server = config["mcpServers"]!["devopsapp"]!;

        Assert.AreEqual("http|http://127.0.0.1:50123/mcp", $"{server["type"]}|{server["url"]}");
        Assert.AreEqual("Bearer ${DEVOPSAPP_MCP_TOKEN}", (string?)server["headers"]!["Authorization"]);
        Assert.AreEqual(1, config["mcpServers"]!.AsObject().Count);
    }

    [TestMethod]
    public void InheritedAnthropicVariablesAndTheOAuthTokenAreRemovedFromTheSubprocess()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = @"C:\bin",
            ["ANTHROPIC_API_KEY"] = "inherited",
            ["anthropic_auth_token"] = "inherited",
            ["ANTHROPIC_BASE_URL"] = "https://elsewhere.example",
            ["CLAUDE_CODE_OAUTH_TOKEN"] = "inherited",
        };

        ClaudeCliSettings.ApplyEnvironment(environment, mcpToken: "session-token", subscriptionToken: null);

        Assert.IsFalse(environment.Keys.Any(k => k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(environment.ContainsKey("CLAUDE_CODE_OAUTH_TOKEN"), "Under the local sign-in no token reaches the CLI.");
        Assert.AreEqual(@"C:\bin|session-token|1", $"{environment["PATH"]}|{environment["DEVOPSAPP_MCP_TOKEN"]}|{environment["CLAUDE_CODE_DISABLE_CLAUDE_MDS"]}");
    }

    [TestMethod]
    public void TheNonStreamingFallbackIsOffSoEveryMessageArrivesAsStreamEvents()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["CLAUDE_CODE_DISABLE_NONSTREAMING_FALLBACK"] = "0" };

        ClaudeCliSettings.ApplyEnvironment(environment, mcpToken: "session-token", subscriptionToken: null);

        Assert.AreEqual("1", environment["CLAUDE_CODE_DISABLE_NONSTREAMING_FALLBACK"]);
    }

    [TestMethod]
    public void TheSubscriptionTokenKindPassesOnlyItsOwnTokenToTheSubprocess()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["CLAUDE_CODE_OAUTH_TOKEN"] = "inherited", ["ANTHROPIC_API_KEY"] = "inherited" };

        ClaudeCliSettings.ApplyEnvironment(environment, mcpToken: "session-token", subscriptionToken: "configured");

        Assert.AreEqual("configured", environment["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.IsFalse(environment.ContainsKey("ANTHROPIC_API_KEY"), "An API key outranks the token in -p mode.");
    }

    [TestMethod]
    public void ThePersonsMessageIsOneStreamJsonUserLine()
    {
        var line = JsonNode.Parse(ClaudeCliSettings.UserMessageLine("List my projects.\n<b>now</b>"))!;

        Assert.AreEqual("user|user|text|List my projects.\n<b>now</b>", $"{line["type"]}|{line["message"]!["role"]}|{line["message"]!["content"]![0]!["type"]}|{line["message"]!["content"]![0]!["text"]}");
    }

    private static string? After(IReadOnlyList<string> arguments, string flag)
    {
        var index = arguments.ToList().IndexOf(flag);
        return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : null;
    }
}
