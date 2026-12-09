using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Reviews;
using Decasoft.DevOpsPlatform.Domain.Reviews;
using Decasoft.DevOpsPlatform.Infrastructure.Claude;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>
/// The prompt version of each reviewer role (docs/23 §4.4, §6.1): the SHA-256 of the engine's settings, the role's prompt and the
/// review schema, computed once at start-up. A role whose prompt and schema pass <see cref="ReviewerPrompts.MaxPromptBytes"/> stops
/// the host from starting, so no review step costs more than the bound.
/// </summary>
internal sealed class ReviewerPromptStamps
{
    private readonly Dictionary<ReviewerRole, (string Version, int Bytes)> _stamps;

    public ReviewerPromptStamps(IReviewModel model, Func<ReviewerRole, string> systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(systemPrompt);
        _stamps = ReviewerRoles.All.ToDictionary(role => role, role =>
        {
            var prompt = systemPrompt(role);
            var bytes = Encoding.UTF8.GetByteCount(prompt) + Encoding.UTF8.GetByteCount(ReviewOutputSchema.Json);
            if (bytes > ReviewerPrompts.MaxPromptBytes)
            {
                throw new InvalidOperationException($"The {role} reviewer's prompt and schema are {bytes} bytes, over the {ReviewerPrompts.MaxPromptBytes} the review cost bound allows.");
            }

            var canonical = new JsonObject
            {
                ["engine"] = JsonNode.Parse(model.SettingsJson),
                ["role"] = role.ToString(),
                ["system"] = prompt,
                ["schema"] = JsonNode.Parse(ReviewOutputSchema.Json),
            }.ToJsonString();
            return (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))), bytes);
        });
    }

    // Approver-side inputs come with part F of DOP-164; until then the host claims only requester-side steps.
    public IReadOnlyList<ReviewerOffer> Offers => [.. _stamps
        .Where(s => s.Key.Side() == ReviewSide.Requester)
        .OrderBy(s => s.Key)
        .Select(s => new ReviewerOffer(s.Key.ToString(), s.Value.Version, s.Value.Bytes))];

    public string Version(ReviewerRole role) => _stamps[role].Version;
}
