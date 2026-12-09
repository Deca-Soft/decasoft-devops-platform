using System.Collections;
using System.Text;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>Where this host serves the catalog over MCP; set once its loopback listener is up.</summary>
public sealed class McpEndpointAddress
{
    public Uri? Endpoint { get; set; }
}

/// <summary>
/// <see cref="IAgentModel"/> through the unmodified <c>claude</c> CLI on the owner's subscription (docs/23 §8.2): one process
/// per turn, in a new empty folder, with no built-in tool, no settings or MCP servers but the generated ones, and the
/// built-in Concise output style. The model's tool calls come back through this host's MCP server.
/// </summary>
public sealed partial class ClaudeCliModel(
    IOptions<ClaudeCliOptions> cliOptions,
    IOptions<ClaudeCredentialOptions> credential,
    IClaudeProcessLauncher launcher,
    McpSessions sessions,
    McpEndpointAddress address,
    TimeProvider time,
    ILogger<ClaudeCliModel> logger) : IAgentModel
{
    /// <summary>How long a tool call waits for the message that holds it to be stored.</summary>
    public TimeSpan ToolCallMatchWait { get; init; } = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(10);

    private static readonly string[] CredentialMarkers = ["not logged in", "/login", "authentication", "unauthorized", "oauth", "invalid api key", "invalid bearer"];

    private static readonly string[] BusyMarkers = ["usage limit", "rate limit", "rate_limit", "overloaded", "credit balance"];

    public string SettingsJson =>
        new JsonObject
        {
            ["engine"] = "ClaudeCli",
            ["model"] = cliOptions.Value.Model,
            ["effort"] = cliOptions.Value.Effort,
            ["settings"] = JsonNode.Parse(ClaudeCliSettings.SettingsJson()),
            ["tools"] = "",
            ["context"] = "transcript-text-v1",
        }.ToJsonString();

    public async Task<ModelTurnEnding> RunTurnAsync(ModelTurnInput input, IModelTurnSink sink, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(sink);
        var endpoint = address.Endpoint ?? throw new InvalidOperationException("The MCP listener is not up yet.");
        var executable = cliOptions.Value.ExecutablePath is { Length: > 0 } configured
            ? configured
            : ClaudeProcessLauncher.FindOnPath(Environment.GetEnvironmentVariable("PATH"));
        if (executable is null)
        {
            LogNoExecutable(logger);
            return ModelTurnEnding.Failed;
        }

        var folder = Directory.CreateTempSubdirectory("devopsapp-agent-");
        var token = McpSessions.NewToken();
        var ledger = new ToolUseLedger();
        IClaudeProcess? process = null;
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, ClaudeCliSettings.SettingsFile), ClaudeCliSettings.SettingsJson(), utf8, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, ClaudeCliSettings.McpConfigFile), ClaudeCliSettings.McpConfigJson(endpoint), utf8, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, ClaudeCliSettings.SystemPromptFile), ChatPrompt.SystemPrompt, utf8, cancellationToken).ConfigureAwait(false);

            using var turn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var registration = sessions.Open(token, new ToolSession(ledger, sink, time, ToolCallMatchWait, turn.Token));
            process = launcher.Start(new ClaudeProcessStart(
                executable, ClaudeCliSettings.Arguments(folder.FullName, cliOptions.Value), folder.FullName, SessionEnvironment(credential.Value, token, input.MaxOutputTokens)));
            using var kill = turn.Token.Register(process.Kill);
            var errors = DrainAsync(process.Errors);

            await process.Input.WriteLineAsync(ClaudeCliSettings.UserMessageLine(input.Prompt).AsMemory(), turn.Token).ConfigureAwait(false);
            await process.Input.FlushAsync(turn.Token).ConfigureAwait(false);

            var ending = await ReadAsync(process, ledger, sink, errors, turn).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return ending;
        }
        finally
        {
            if (process is not null)
            {
                await EndAsync(process).ConfigureAwait(false);
            }

            Delete(folder);
        }
    }

    // Kill is asynchronous: the tree is killed, and the folder deleted, only once the CLI has exited.
    private async Task EndAsync(IClaudeProcess process)
    {
        using (process)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }

            using var exit = new CancellationTokenSource(ExitWait, time);
            try
            {
                await process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (exit.IsCancellationRequested)
            {
                LogNotExited(logger);
            }
        }
    }

    internal static ModelTurnEnding Classify(TurnResult? result, int? lastStatus, string? lastStopReason, string errors, string? errorKind = null)
    {
        if (result is { IsError: false, Subtype: "success" })
        {
            return lastStopReason switch
            {
                "refusal" => ModelTurnEnding.Refused,
                "max_tokens" => ModelTurnEnding.TooLong,
                _ => ModelTurnEnding.Completed,
            };
        }

        switch (errorKind)
        {
            case "authentication_failed":
                return ModelTurnEnding.CredentialRejected;
            case "rate_limit":
                return ModelTurnEnding.Busy;
            case "max_output_tokens":
                return ModelTurnEnding.TooLong;
        }

        var text = $"{result?.Text} {errors}";
        if (lastStatus is 401 or 403 || CredentialMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return ModelTurnEnding.CredentialRejected;
        }

        if (lastStatus is 429 or 529 || BusyMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return ModelTurnEnding.Busy;
        }

        return lastStopReason switch
        {
            "refusal" => ModelTurnEnding.Refused,
            "max_tokens" => ModelTurnEnding.TooLong,
            _ => ModelTurnEnding.Failed,
        };
    }

    private async Task<ModelTurnEnding> ReadAsync(IClaudeProcess process, ToolUseLedger ledger, IModelTurnSink sink, Task<string> errors, CancellationTokenSource turn)
    {
        var reader = new ClaudeStreamReader();
        TurnResult? result = null;
        int? lastStatus = null;
        string? lastStopReason = null;
        var delivered = 0;
        string? errorKind = null;
        while (result is null && await process.Output.ReadLineAsync(turn.Token).ConfigureAwait(false) is { } line)
        {
            foreach (var streamEvent in reader.Read(line))
            {
                switch (streamEvent)
                {
                    case SessionStarted started:
                        LogSessionStarted(logger, started.OutputStyle is { } style && style.All(char.IsAsciiLetterOrDigit) ? style : "unknown");
                        break;
                    case MessageFinished finished:
                        lastStopReason = finished.Message.StopReason;
                        if (!await sink.OnMessageAsync(finished.Message, turn.Token).ConfigureAwait(false))
                        {
                            await turn.CancelAsync().ConfigureAwait(false);
                            return ModelTurnEnding.Failed;
                        }

                        delivered++;
                        ledger.Add(finished.ToolUses);
                        break;
                    case UnstreamedMessage:
                        LogEnded(logger, ModelTurnEnding.Failed, "unstreamed_message", lastStatus ?? 0);
                        await turn.CancelAsync().ConfigureAwait(false);
                        return ModelTurnEnding.Failed;
                    case ApiErrorSeen error:
                        lastStatus = error.Status ?? lastStatus;
                        break;
                    case CliErrorSeen cliError:
                        errorKind = cliError.Kind ?? errorKind;
                        break;
                    case TurnResult ended:
                        result = ended;
                        break;
                }
            }
        }

        process.Input.Close();
        using var exit = new CancellationTokenSource(ExitWait, time);
        try
        {
            await process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (exit.IsCancellationRequested)
        {
            process.Kill();
        }

        var ending = Classify(result, lastStatus, lastStopReason, await errors.ConfigureAwait(false), errorKind);
        if (ending == ModelTurnEnding.Completed && delivered == 0)
        {
            // A success with no stored message would finish the turn with no reply.
            ending = ModelTurnEnding.Failed;
        }

        if (ending != ModelTurnEnding.Completed)
        {
            LogEnded(logger, ending, result?.Subtype ?? "none", lastStatus ?? 0);
        }

        return ending;
    }

    internal static Dictionary<string, string?> SessionEnvironment(ClaudeCredentialOptions credential, string? mcpToken, int? maxOutputTokens)
    {
        var environment = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = (string?)entry.Value;
        }

        var subscriptionToken = credential.Kind == ClaudeCredentialKind.ClaudeCliToken ? credential.Secret : null;
        ClaudeCliSettings.ApplyEnvironment(environment, mcpToken, subscriptionToken, maxOutputTokens);
        return environment;
    }

    // Kept only to classify a failure; the CLI's own messages may quote the conversation, so they are never logged.
    internal static async Task<string> DrainAsync(TextReader errors)
    {
        var tail = new StringBuilder();
        while (await errors.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            tail.AppendLine(line);
            if (tail.Length > 8_192)
            {
                tail.Remove(0, tail.Length - 4_096);
            }
        }

        return tail.ToString();
    }

    private void Delete(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(recursive: true);
        }
        catch (IOException)
        {
            LogFolderKept(logger);
        }
        catch (UnauthorizedAccessException)
        {
            LogFolderKept(logger);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "No claude executable was found on PATH or in Agent:ExecutablePath; the turn fails.")]
    private static partial void LogNoExecutable(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "The claude CLI session started with output style {OutputStyle}.")]
    private static partial void LogSessionStarted(ILogger logger, string outputStyle);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The claude CLI turn ended as {Ending}: result {Subtype}, last API status {Status}.")]
    private static partial void LogEnded(ILogger logger, ModelTurnEnding ending, string subtype, int status);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "A CLI session folder could not be deleted and stays in the temporary folder.")]
    private static partial void LogFolderKept(ILogger logger);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "The killed claude CLI did not exit in time; its folder is deleted anyway.")]
    private static partial void LogNotExited(ILogger logger);

    private sealed class ToolSession(ToolUseLedger ledger, IModelTurnSink sink, TimeProvider time, TimeSpan matchWait, CancellationToken turn) : IMcpToolSession
    {
        public async Task<ToolOutcome> CallAsync(string name, JsonNode? arguments, CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(turn, cancellationToken);
            var id = await ledger.TakeAsync(name, arguments, matchWait, time, linked.Token).ConfigureAwait(false);
            return id is null
                ? new ToolOutcome("""{"error":{"code":"agent.tool_call.unknown_tool_use","message":"The call matches no tool use of the stored reply."}}""", IsError: true)
                : await sink.CallToolAsync(id, linked.Token).ConfigureAwait(false);
        }
    }
}
