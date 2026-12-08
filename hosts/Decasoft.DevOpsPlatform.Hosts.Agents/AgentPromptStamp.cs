using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decasoft.DevOpsPlatform.Application.Conversations.Agent;
using Decasoft.DevOpsPlatform.Application.Conversations.Tools;

namespace Decasoft.DevOpsPlatform.Hosts.Agents;

/// <summary>
/// The prompt version this host claims with (docs/23 §6.1): the SHA-256 of everything that shapes the model's behaviour,
/// computed once at start-up. A changed prompt, tool, model, effort or output style is a new version, never an edit in place.
/// </summary>
internal sealed class AgentPromptStamp
{
    public AgentPromptStamp(IAgentModel model, string systemPrompt, IReadOnlyList<ToolDefinition> tools)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(tools);
        var toolsJson = new JsonArray([.. tools.Select(tool => (JsonNode)new JsonObject
        {
            ["name"] = tool.Name,
            ["description"] = tool.Description,
            ["input_schema"] = tool.InputSchema.DeepClone(),
            ["strict"] = tool.Strict,
        })]).ToJsonString();
        var canonical = new JsonObject
        {
            ["engine"] = JsonNode.Parse(model.SettingsJson),
            ["system"] = systemPrompt,
            ["tools"] = JsonNode.Parse(toolsJson),
        }.ToJsonString();
        Version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        Bytes = Encoding.UTF8.GetByteCount(systemPrompt) + Encoding.UTF8.GetByteCount(toolsJson);
    }

    public string Version { get; }

    public int Bytes { get; }
}
