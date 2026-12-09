using System.Text.Json;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Agent;

/// <summary>One whole API message the model produced: the <c>content</c> array as the Messages API shapes it.</summary>
/// <param name="Usage">The API's <c>usage</c>, null when the engine gave none.</param>
public sealed record ModelMessage(JsonElement Content, JsonElement? Usage, string? StopReason, string? ServedModel);

/// <param name="Content">The result text the model reads.</param>
public sealed record ToolOutcome(string Content, bool IsError);

/// <summary>How a model turn ended, as far as the engine can tell.</summary>
public enum ModelTurnEnding
{
    /// <summary>The model answered and stopped on its own.</summary>
    Completed,

    /// <summary>The model refused (<c>stop_reason: refusal</c>).</summary>
    Refused,

    /// <summary>The last message stopped at <c>max_tokens</c>.</summary>
    TooLong,

    /// <summary>Rate or usage limits, or the service overloaded.</summary>
    Busy,

    /// <summary>The credential or sign-in was refused.</summary>
    CredentialRejected,

    /// <summary>Anything else: the engine failed or ended without a result.</summary>
    Failed,
}

/// <summary>Where a turn's output goes while the model runs: the Agents host stores each message and dispatches each tool call.</summary>
public interface IModelTurnSink
{
    /// <summary>Called once per finished API message, in order, before any tool call it holds is dispatched.</summary>
    /// <returns>False to stop the turn: the message was not accepted.</returns>
    Task<bool> OnMessageAsync(ModelMessage message, CancellationToken cancellationToken);

    /// <summary>A tool call of a message <see cref="OnMessageAsync"/> accepted, by its <c>tool_use</c> id.</summary>
    Task<ToolOutcome> CallToolAsync(string toolUseId, CancellationToken cancellationToken);
}

/// <param name="Prompt">The text the model answers: the conversation so far and the person's new message.</param>
/// <param name="MaxOutputTokens">The output tokens the Web host reserved for the turn's model call; null leaves the engine's own.</param>
public sealed record ModelTurnInput(string Prompt, int? MaxOutputTokens = null);

/// <summary>
/// The model engine of the Agents host (docs/23 §8): runs one turn of the conversation, model calls and tool calls alike,
/// through <see cref="IModelTurnSink"/>. Cancellation stops the model at once.
/// </summary>
public interface IAgentModel
{
    /// <summary>The engine's settings that shape what the model does, hashed into the prompt version.</summary>
    string SettingsJson { get; }

    Task<ModelTurnEnding> RunTurnAsync(ModelTurnInput input, IModelTurnSink sink, CancellationToken cancellationToken);
}
