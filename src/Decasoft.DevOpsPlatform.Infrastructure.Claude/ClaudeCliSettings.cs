using Decasoft.DevOpsPlatform.Application.Reviews;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>The model settings of docs/23 §8 the CLI takes, from app configuration section <c>Agent</c>.</summary>
public sealed class ClaudeCliOptions
{
    public const string SectionName = "Agent";

    public static readonly IReadOnlyList<string> Efforts = ["low", "medium", "high", "xhigh", "max"];

    public string Model { get; set; } = "claude-opus-5-5";

    public string Effort { get; set; } = "medium";

    /// <summary>The <c>claude</c> executable; empty: the first one on <c>PATH</c>.</summary>
    public string? ExecutablePath { get; set; }
}

public sealed class ClaudeCliOptionsValidator : IValidateOptions<ClaudeCliOptions>
{
    public ValidateOptionsResult Validate(string? name, ClaudeCliOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Model) || !options.Model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '[' or ']'))
        {
            failures.Add("Agent:Model must be a model name such as claude-opus-5-5.");
        }

        if (!ClaudeCliOptions.Efforts.Contains(options.Effort, StringComparer.Ordinal))
        {
            failures.Add($"Agent:Effort must be one of {string.Join(", ", ClaudeCliOptions.Efforts)}.");
        }

        if (!string.IsNullOrEmpty(options.ExecutablePath) && !Path.IsPathFullyQualified(options.ExecutablePath))
        {
            failures.Add("Agent:ExecutablePath must be an absolute path.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// What one CLI session runs with (docs/23 §8.2): the arguments, the generated settings and MCP configuration, and the
/// environment. Pure, so each rule has a test.
/// </summary>
public static class ClaudeCliSettings
{
    public const string McpServerName = "devopsapp";

    /// <summary>The prefix the CLI gives the catalog's tools: <c>mcp__devopsapp__projects_list_mine_v1</c>.</summary>
    public const string McpToolPrefix = "mcp__" + McpServerName + "__";

    public const string McpTokenVariable = "DEVOPSAPP_MCP_TOKEN";

    /// <summary>Claude Code's built-in style: the result first, no preamble, no narration, no recap (Sebs, DOP-161 comment 10187).</summary>
    public const string OutputStyle = "Concise";

    public const string SettingsFile = "settings.json";

    public const string McpConfigFile = "mcp.json";

    public const string SystemPromptFile = "system-prompt.md";

    /// <summary>
    /// The CLI gives up on an MCP call after this long. One attempt of the host's tool call (75 s) ends first; a call the host
    /// tries again can still be cut here, and the model then reads it as failed.
    /// </summary>
    public const int McpToolTimeoutMilliseconds = 90_000;

    /// <summary>
    /// Claude Code's built-in tools, all denied to a reviewer by name (docs/23 §4.4 "Fresh context, no tools"). A reviewer runs
    /// without <c>--tools ""</c> until the first live run shows it keeps the tool <c>--json-schema</c> answers through (<c>StructuredOutput</c>).
    /// </summary>
    public static readonly IReadOnlyList<string> ReviewerDisallowedTools =
    [
        "Agent", "Task", "AskUserQuestion", "Bash", "BashOutput", "KillShell", "Edit", "MultiEdit", "Write", "Read", "NotebookEdit", "NotebookRead",
        "Glob", "Grep", "LS", "LSP", "WebFetch", "WebSearch", "TodoWrite", "Skill", "SlashCommand", "ToolSearch", "ExitPlanMode", "EnterPlanMode",
        "PowerShell", "Monitor", "TaskOutput", "TaskStop", "SendMessage", "EnterWorktree", "ExitWorktree",
    ];

    /// <summary>
    /// A reviewer step (docs/23 §4.4): one structured answer, read as the <c>structured_output</c> of <c>--output-format json</c>;
    /// the schema inline, the input on standard input, no MCP server and no built-in tool.
    /// </summary>
    public static IReadOnlyList<string> ReviewArguments(string sessionFolder, ClaudeCliOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            "--print",
            "--output-format", "json",
            "--json-schema", ReviewOutputSchema.Json,
            "--no-session-persistence",
            "--setting-sources", string.Empty,
            "--settings", Path.Combine(sessionFolder, SettingsFile),
            "--strict-mcp-config",
            "--disallowedTools", string.Join(',', ReviewerDisallowedTools),
            "--permission-prompts", "none",
            "--system-prompt-file", Path.Combine(sessionFolder, SystemPromptFile),
            "--model", options.Model,
            "--effort", options.Effort,
        ];
    }

    public static IReadOnlyList<string> Arguments(string sessionFolder, ClaudeCliOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return
        [
            "--print",
            "--input-format", "stream-json",
            "--output-format", "stream-json",
            "--include-partial-messages",
            "--verbose",
            "--no-session-persistence",
            "--setting-sources", string.Empty,
            "--settings", Path.Combine(sessionFolder, SettingsFile),
            "--strict-mcp-config",
            "--mcp-config", Path.Combine(sessionFolder, McpConfigFile),
            "--tools", string.Empty,
            "--allowedTools", "mcp__" + McpServerName,
            "--permission-prompts", "none",
            "--system-prompt-file", Path.Combine(sessionFolder, SystemPromptFile),
            "--model", options.Model,
            "--effort", options.Effort,
        ];
    }

    /// <summary>The <c>--settings</c> file: the output style, and nothing else the CLI could load from the person's own settings.</summary>
    public static string SettingsJson() =>
        new JsonObject
        {
            ["outputStyle"] = OutputStyle,
            ["includeCoAuthoredBy"] = false,
            ["enableAllProjectMcpServers"] = false,
        }.ToJsonString();

    /// <summary>The token is named by variable, never written: the CLI expands it from its own environment.</summary>
    public static string McpConfigJson(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [McpServerName] = new JsonObject
                {
                    ["type"] = "http",
                    ["url"] = endpoint.AbsoluteUri,
                    ["headers"] = new JsonObject { ["Authorization"] = "Bearer ${" + McpTokenVariable + "}" },
                },
            },
        }.ToJsonString();
    }

    /// <summary>
    /// The subprocess's environment, from a copy of the host's: every inherited <c>ANTHROPIC_*</c> variable and
    /// <c>CLAUDE_CODE_OAUTH_TOKEN</c> removed, so none can replace the chosen credential (docs/23 §8.2).
    /// </summary>
    /// <param name="mcpToken">Null for a session with no MCP server, such as a reviewer's.</param>
    /// <param name="subscriptionToken">Under <see cref="ClaudeCredentialKind.ClaudeCliToken"/> only; null keeps the CLI's own sign-in.</param>
    public static void ApplyEnvironment(IDictionary<string, string?> environment, string? mcpToken, string? subscriptionToken, int? maxOutputTokens = null)
    {
        ArgumentNullException.ThrowIfNull(environment);
        foreach (var key in environment.Keys.ToList())
        {
            if (key.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)
                || ClaudeCredentialOptions.InheritedCredentialVariables.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                environment.Remove(key);
            }
        }

        environment["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1";
        environment["CLAUDE_CODE_DISABLE_BACKGROUND_TASKS"] = "1";

        // A non-streaming retry writes its message with no stream events, which the adapter can't store whole (docs/23 §8.2).
        environment["CLAUDE_CODE_DISABLE_NONSTREAMING_FALLBACK"] = "1";
        if (maxOutputTokens is > 0)
        {
            environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = maxOutputTokens.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (mcpToken is not null)
        {
            environment["MCP_TOOL_TIMEOUT"] = McpToolTimeoutMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            environment[McpTokenVariable] = mcpToken;
        }

        if (subscriptionToken is not null)
        {
            environment["CLAUDE_CODE_OAUTH_TOKEN"] = subscriptionToken;
        }
    }

    /// <summary>The person's message as one stream-json input line.</summary>
    public static string UserMessageLine(string prompt) =>
        JsonSerializer.Serialize(new
        {
            type = "user",
            message = new { role = "user", content = new[] { new { type = "text", text = prompt } } },
        });
}
