using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Decasoft.DevOpsPlatform.Infrastructure.Claude;

/// <summary>
/// <see cref="IReviewModel"/> through the unmodified <c>claude</c> CLI (docs/23 §4.4, §8.2): one process per step, in a new empty
/// folder, with the role's prompt, the review schema through <c>--json-schema</c>, no MCP server and no built-in tool. The answer
/// is the result's <c>structured_output</c>; a result that is an error or holds none fails the step.
/// </summary>
public sealed partial class ClaudeCliReviewer(
    IOptions<ClaudeCliOptions> cliOptions,
    IOptions<ClaudeCredentialOptions> credential,
    IClaudeProcessLauncher launcher,
    TimeProvider time,
    ILogger<ClaudeCliReviewer> logger) : IReviewModel
{
    /// <summary>The most result text read; a longer result is not the small object the schema allows, and fails the step.</summary>
    public const int MaxResultCharacters = 1_048_576;

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(10);

    private static readonly HashSet<string> UsageCounts = new(StringComparer.Ordinal)
    {
        "input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens",
    };

    public string SettingsJson =>
        new JsonObject
        {
            ["engine"] = "ClaudeCli",
            ["model"] = cliOptions.Value.Model,
            ["effort"] = cliOptions.Value.Effort,
            ["settings"] = JsonNode.Parse(ClaudeCliSettings.SettingsJson()),
            ["disallowedTools"] = string.Join(',', ClaudeCliSettings.ReviewerDisallowedTools),
            ["output"] = "json-schema-v1",
        }.ToJsonString();

    public async Task<ReviewModelResult> RunReviewAsync(ReviewModelInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var executable = cliOptions.Value.ExecutablePath is { Length: > 0 } configured
            ? configured
            : ClaudeProcessLauncher.FindOnPath(Environment.GetEnvironmentVariable("PATH"));
        if (executable is null)
        {
            LogNoExecutable(logger);
            return Failed;
        }

        var folder = Directory.CreateTempSubdirectory("devopsapp-review-");
        IClaudeProcess? process = null;
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, ClaudeCliSettings.SettingsFile), ClaudeCliSettings.SettingsJson(), utf8, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, ClaudeCliSettings.SystemPromptFile), ReviewerPrompts.SystemPrompt(input.Role), utf8, cancellationToken).ConfigureAwait(false);

            process = launcher.Start(new ClaudeProcessStart(
                executable,
                ClaudeCliSettings.ReviewArguments(folder.FullName, cliOptions.Value),
                folder.FullName,
                ClaudeCliModel.SessionEnvironment(credential.Value, mcpToken: null, input.MaxOutputTokens)));
            using var kill = cancellationToken.Register(process.Kill);
            var errors = ClaudeCliModel.DrainAsync(process.Errors);

            // The input goes on standard input: at up to 200 KiB it would not fit a Windows command line.
            await process.Input.WriteAsync(input.InputJson.AsMemory(), cancellationToken).ConfigureAwait(false);
            await process.Input.FlushAsync(cancellationToken).ConfigureAwait(false);
            process.Input.Close();

            var text = await ReadAsync(process.Output, cancellationToken).ConfigureAwait(false);
            await WaitForExitAsync(process).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return Interpret(text, await errors.ConfigureAwait(false));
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

    private static ReviewModelResult Failed { get; } = new(ModelTurnEnding.Failed, null, null, null);

    private ReviewModelResult Interpret(string? text, string errors)
    {
        JsonObject? result = null;
        try
        {
            result = text is null ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (result is null || Text(result["type"]) != "result")
        {
            LogEnded(logger, ModelTurnEnding.Failed, "none");
            return Failed;
        }

        var isError = result["is_error"] is JsonValue flag && flag.TryGetValue<bool>(out var error) && error;
        var subtype = Text(result["subtype"]);
        var classified = ClaudeCliModel.Classify(new TurnResult(isError, subtype, Text(result["result"]) ?? string.Empty), null, null, errors);
        var usage = Usage(result["usage"]);
        var served = result["modelUsage"] is JsonObject models && models.Count == 1 ? models.First().Key : null;
        if (classified is ModelTurnEnding.CredentialRejected or ModelTurnEnding.Busy)
        {
            LogEnded(logger, classified, subtype ?? "none");
            return new(classified, null, usage, served);
        }

        if (isError || subtype != "success" || result["structured_output"] is not JsonObject output)
        {
            LogEnded(logger, ModelTurnEnding.Failed, subtype ?? "none");
            return new(ModelTurnEnding.Failed, null, usage, served);
        }

        return new(ModelTurnEnding.Completed, JsonSerializer.SerializeToElement(output), usage, served);
    }

    private static JsonElement? Usage(JsonNode? usage)
    {
        if (usage is not JsonObject counts)
        {
            return null;
        }

        var kept = new JsonObject();
        foreach (var (key, value) in counts)
        {
            if (UsageCounts.Contains(key) && value is JsonValue number && number.TryGetValue<long>(out var count))
            {
                kept[key] = count;
            }
        }

        return kept.Count == 0 ? null : JsonSerializer.SerializeToElement(kept);
    }

    private static async Task<string?> ReadAsync(TextReader output, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        while (await output.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (text.Length + line.Length > MaxResultCharacters)
            {
                return null;
            }

            text.AppendLine(line);
        }

        return text.ToString();
    }

    private async Task WaitForExitAsync(IClaudeProcess process)
    {
        using var exit = new CancellationTokenSource(ExitWait, time);
        try
        {
            await process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (exit.IsCancellationRequested)
        {
            process.Kill();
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

    private void Delete(DirectoryInfo folder)
    {
        try
        {
            folder.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LogFolderKept(logger);
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "No claude executable was found on PATH or in Agent:ExecutablePath; the review step fails.")]
    private static partial void LogNoExecutable(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The claude CLI review step ended as {Ending} with no usable output: result {Subtype}.")]
    private static partial void LogEnded(ILogger logger, ModelTurnEnding ending, string subtype);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "A review session folder could not be deleted and stays in the temporary folder.")]
    private static partial void LogFolderKept(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The killed claude CLI did not exit in time; its folder is deleted anyway.")]
    private static partial void LogNotExited(ILogger logger);
}
