using System.Text;
using System.Text.Json;
using Decasoft.DevOpsPlatform.Application.Secrets;
using Decasoft.DevOpsPlatform.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.Application.Conversations;

public sealed record AssistantToolUse(string Id, string Name, JsonElement Input);

/// <param name="Json">The <c>content</c> array exactly as received.</param>
public sealed record AssistantContent(string Json, IReadOnlyList<string> Texts, IReadOnlyList<AssistantToolUse> ToolUses);

/// <param name="Code">Null when the output may be stored as it is; otherwise why it is withheld.</param>
/// <param name="Canary">A canary was found, which also closes the conversation (docs/23 §9).</param>
public sealed record OutputScan(string? Code, bool Canary, IReadOnlyList<int> DetectorKinds);

/// <summary>
/// What an assistant message must pass before <c>complete</c> stores it (docs/23 §4.1, §9): its shape, its size, and the secret
/// scanner over its text and its <c>tool_use</c> inputs.
/// </summary>
public sealed partial class AgentOutputCheck(ISecretScanner secrets, AgentLimits limits, ILogger<AgentOutputCheck> logger)
{
    public const string AssistantRole = "assistant";

    public const string RoleReason = "role";
    public const string ShapeReason = "shape";
    public const string BlockTypeReason = "block_type";
    public const string SizeReason = "size";
    public const string ToolUseReason = "tool_use";

    /// <summary>Where the ledger says withheld model output was going.</summary>
    public const string ModelOutputWhere = "model_output";

    private static readonly HashSet<string> BlockTypes = new(StringComparer.Ordinal) { "text", "thinking", "redacted_thinking", "tool_use", "fallback" };

    private static readonly SecretScanRefusal Refusal = new(AgentErrors.OutputWithheld, AgentErrors.OutputScanTooLong, AgentErrors.OutputScanOutOfTime);

    /// <returns>Null when the message is accepted; otherwise the stable reason it is refused.</returns>
    public string? RefusalReason(string? role, JsonElement content, out AssistantContent? accepted)
    {
        accepted = null;
        if (!string.Equals(role, AssistantRole, StringComparison.Ordinal))
        {
            return RoleReason;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return ShapeReason;
        }

        var json = content.GetRawText();
        if (Encoding.UTF8.GetByteCount(json) > limits.MaxAssistantMessageBytes)
        {
            return SizeReason;
        }

        List<string> texts = [];
        List<AssistantToolUse> toolUses = [];
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object || !block.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            {
                return ShapeReason;
            }

            var kind = type.GetString()!;
            if (!BlockTypes.Contains(kind))
            {
                return BlockTypeReason;
            }

            if (kind == "text")
            {
                if (!block.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                {
                    return ShapeReason;
                }

                texts.Add(text.GetString()!);
            }
            else if (kind == "tool_use")
            {
                if (ToolUse(block) is not { } toolUse || toolUses.Any(other => other.Id == toolUse.Id))
                {
                    return ToolUseReason;
                }

                toolUses.Add(toolUse);
            }
        }

        accepted = new AssistantContent(json, texts, toolUses);
        return null;
    }

    public OutputScan Scan(AssistantContent content, int turnId)
    {
        ArgumentNullException.ThrowIfNull(content);
        List<string?> codes = [];
        List<int> kinds = [];
        var canary = false;
        foreach (var text in content.Texts)
        {
            var scan = secrets.Scan(text);
            codes.Add(Refusal.CodeFor(scan));
            kinds.AddRange(scan.Hits.Select(hit => (int)hit.Kind));
            canary |= scan.CanaryFound;
        }

        foreach (var toolUse in content.ToolUses)
        {
            var scan = secrets.ScanJson(toolUse.Input);
            codes.Add(Refusal.CodeFor(scan));
            kinds.AddRange(scan.Hits.Select(hit => (int)hit.Kind));
            canary |= scan.CanaryFound;
        }

        // A secret found wins over a scan that could not finish, and a text too long over one out of time.
        string[] order = [AgentErrors.OutputWithheld, AgentErrors.OutputScanTooLong, AgentErrors.OutputScanOutOfTime];
        var code = order.FirstOrDefault(codes.Contains);
        if (code is not null)
        {
            LogWithheld(logger, code, turnId, canary);
        }

        return new OutputScan(code, canary, kinds);
    }

    /// <summary>The fixed text a withheld message is stored with, in place of everything the model wrote.</summary>
    public static string WithheldContent(string code) =>
        JsonSerializer.Serialize(new[]
        {
            new
            {
                type = "text",
                text = code == AgentErrors.OutputWithheld
                    ? "This reply was withheld because it looked like a secret."
                    : "This reply was withheld because the secret check could not finish.",
            },
        });

    private static AssistantToolUse? ToolUse(JsonElement block) =>
        block.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && ToolIdentifiers.IsToolUseId(id.GetString())
        && block.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && ToolIdentifiers.IsToolName(name.GetString())
        && block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object
            ? new AssistantToolUse(id.GetString()!, name.GetString()!, input.Clone())
            : null;

    [LoggerMessage(EventId = 3, EventName = "AgentOutputWithheld", Level = LogLevel.Warning, Message = "{Code}: the model output of turn {TurnId} was withheld; a canary was found: {Canary}.")]
    private static partial void LogWithheld(ILogger logger, string code, int turnId, bool canary);
}
