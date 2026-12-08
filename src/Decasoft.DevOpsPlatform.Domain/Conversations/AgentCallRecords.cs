using System.Security.Cryptography;
using System.Text;
using Decasoft.DevOpsPlatform.Domain.Audit;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>One model call attempt of a turn, inserted once when it completes; nothing updates it (docs/23 §6, §10).</summary>
public sealed class AgentModelCall
{
    public const int StopReasonMaxLength = 32;

    public const int ModelMaxLength = 64;

    public const int SystemNoticeCodeMaxLength = 64;

    public const int UsageMaxLength = 16_384;

    private AgentModelCall()
    {
    }

    public int Id { get; private set; }

    public int TurnId { get; private set; }

    public int Sequence { get; private set; }

    public byte Attempt { get; private set; }

    public string? StopReason { get; private set; }

    public string? ServedModel { get; private set; }

    /// <summary>The API's <c>usage</c>, with <c>usage.iterations</c>, as received.</summary>
    public string? UsageJson { get; private set; }

    public long CacheReadTokens { get; private set; }

    public long CacheWriteTokens { get; private set; }

    /// <summary>Null until the call is priced: a 0 would read as a call measured at no cost (DOP-160 decision 1).</summary>
    public long? SettledMicroUsd { get; private set; }

    public string? SystemNoticeCode { get; private set; }

    public DateTimeOffset CompletedAtUtc { get; private set; }

    public static AgentModelCall Record(
        int turnId, int sequence, byte attempt, string? stopReason, string? servedModel, string? usageJson, long cacheReadTokens, long cacheWriteTokens,
        long? settledMicroUsd, string? systemNoticeCode, DateTimeOffset completedAtUtc)
    {
        if (turnId < 1 || sequence < 1 || attempt < 1 || cacheReadTokens < 0 || cacheWriteTokens < 0 || settledMicroUsd < 0
            || stopReason?.Length > StopReasonMaxLength || servedModel?.Length > ModelMaxLength || usageJson?.Length > UsageMaxLength
            || systemNoticeCode?.Length > SystemNoticeCodeMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A model call needs its turn, a sequence, an attempt and values within their limits.");
        }

        return new AgentModelCall
        {
            TurnId = turnId,
            Sequence = sequence,
            Attempt = attempt,
            StopReason = stopReason,
            ServedModel = servedModel,
            UsageJson = usageJson,
            CacheReadTokens = cacheReadTokens,
            CacheWriteTokens = cacheWriteTokens,
            SettledMicroUsd = settledMicroUsd,
            SystemNoticeCode = systemNoticeCode,
            CompletedAtUtc = completedAtUtc.ToUniversalTime(),
        };
    }
}

/// <summary>
/// Insert-only, keyed by the API's <c>tool_use.id</c> within its conversation, which compares by code point exactly as the audit
/// ledger's key does (docs/23 §6, §7).
/// </summary>
public sealed class AgentToolCallStart
{
    public const int JsonMaxLength = 262_144;

    private AgentToolCallStart()
    {
    }

    public int Id { get; private set; }

    public int ConversationId { get; private set; }

    public string ToolUseId { get; private set; } = string.Empty;

    public int TurnId { get; private set; }

    public string ToolName { get; private set; } = string.Empty;

    public string InputJson { get; private set; } = string.Empty;

    public byte[] InputSha256 { get; private set; } = [];

    public DateTimeOffset StartedAtUtc { get; private set; }

    public static AgentToolCallStart Record(int conversationId, string toolUseId, int turnId, string toolName, string inputJson, DateTimeOffset startedAtUtc)
    {
        if (conversationId < 1 || turnId < 1 || !ToolIdentifiers.IsToolUseId(toolUseId) || !ToolIdentifiers.IsToolName(toolName) || string.IsNullOrEmpty(inputJson) || inputJson.Length > JsonMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A tool call needs its conversation, its turn, the API's ids and its input.");
        }

        return new AgentToolCallStart
        {
            ConversationId = conversationId,
            ToolUseId = toolUseId,
            TurnId = turnId,
            ToolName = toolName,
            InputJson = inputJson,
            InputSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(inputJson)),
            StartedAtUtc = startedAtUtc.ToUniversalTime(),
        };
    }
}

/// <summary>Insert-only: the result of the tool call with the same key; a call has at most one.</summary>
public sealed class AgentToolCallResult
{
    public const int CodeMaxLength = 64;

    private AgentToolCallResult()
    {
    }

    public int Id { get; private set; }

    public int ConversationId { get; private set; }

    public string ToolUseId { get; private set; } = string.Empty;

    public string ResultJson { get; private set; } = string.Empty;

    public byte[] ResultSha256 { get; private set; } = [];

    public bool IsError { get; private set; }

    public string? Code { get; private set; }

    public DateTimeOffset CompletedAtUtc { get; private set; }

    public static AgentToolCallResult Record(int conversationId, string toolUseId, string resultJson, bool isError, string? code, DateTimeOffset completedAtUtc)
    {
        if (conversationId < 1 || !ToolIdentifiers.IsToolUseId(toolUseId) || string.IsNullOrEmpty(resultJson)
            || resultJson.Length > AgentToolCallStart.JsonMaxLength || code?.Length > CodeMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A tool result needs its conversation, the API's id and its result.");
        }

        return new AgentToolCallResult
        {
            ConversationId = conversationId,
            ToolUseId = toolUseId,
            ResultJson = resultJson,
            ResultSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(resultJson)),
            IsError = isError,
            Code = code,
            CompletedAtUtc = completedAtUtc.ToUniversalTime(),
        };
    }
}

internal static class ToolIdentifiers
{
    // The Messages API's pattern for tool_use.id and tool names, the same as the ledger's checks: ^[a-zA-Z0-9_-]+$.
    public static bool IsToolUseId(string? value) => IsApiIdentifier(value, AuditEntry.ToolUseIdMaxLength);

    public static bool IsToolName(string? value) => IsApiIdentifier(value, AuditEntry.ToolNameMaxLength);

    private static bool IsApiIdentifier(string? value, int maxLength) =>
        !string.IsNullOrEmpty(value) && value.Length <= maxLength && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
