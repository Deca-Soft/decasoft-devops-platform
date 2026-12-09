using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Application.Conversations.Agent;

/// <param name="InputJson">The input the Web host built at claim; the model reads it as data.</param>
/// <param name="MaxOutputTokens">The output tokens the Web host reserved for the step.</param>
public sealed record ReviewModelInput(ReviewerRole Role, string InputJson, int MaxOutputTokens);

/// <param name="Output">The object shaped by the review schema; null when the engine gave none, which fails the step.</param>
/// <param name="Usage">The API's <c>usage</c>, null when the engine gave none.</param>
public sealed record ReviewModelResult(ModelTurnEnding Ending, JsonElement? Output, JsonElement? Usage, string? ServedModel);

/// <summary>
/// The model engine of a submit-check reviewer (docs/23 §4.4 "Fresh context, no tools"): one structured answer to one input,
/// under the role's own prompt, with no tool and no conversation. Cancellation stops the model at once.
/// </summary>
public interface IReviewModel
{
    /// <summary>The engine's settings that shape what a reviewer does, hashed into each role's prompt version.</summary>
    string SettingsJson { get; }

    Task<ReviewModelResult> RunReviewAsync(ReviewModelInput input, CancellationToken cancellationToken);
}
