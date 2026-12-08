using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Conversations;

/// <summary>
/// A frozen system prompt and tool set, named by the SHA-256 the Agents host computes over it (docs/23 §6.1). The hash is the
/// natural key, like <c>Users.ObjectId</c>. No <c>Version</c>: <see cref="LastClaimUtc"/> only moves forward by a conditional UPDATE
/// (docs/17 "Concurrency").
/// </summary>
public sealed class AgentPromptVersion
{
    /// <summary>Lowercase hex of a SHA-256.</summary>
    public const int PromptVersionLength = 64;

    public const int RoleMaxLength = 32;

    public const int FallbackModelsMaxLength = 512;

    private AgentPromptVersion()
    {
    }

    public int Id { get; private set; }

    public string PromptVersion { get; private set; } = string.Empty;

    /// <summary>Chat, or a reviewer role (docs/23 §4.4).</summary>
    public string Role { get; private set; } = string.Empty;

    public int PromptBytes { get; private set; }

    public string? FallbackModels { get; private set; }

    public DateTimeOffset? LastClaimUtc { get; private set; }

    public static AgentPromptVersion Register(string promptVersion, string role, int promptBytes, string? fallbackModels)
    {
        if (!IsPromptVersion(promptVersion) || string.IsNullOrEmpty(role) || role.Length > RoleMaxLength || promptBytes < 1
            || fallbackModels?.Length > FallbackModelsMaxLength)
        {
            throw new DomainException(ConversationErrorCodes.ReferenceInvalid, DomainErrorKind.Validation, "A prompt version needs its hash, its role and its size.");
        }

        return new AgentPromptVersion { PromptVersion = promptVersion, Role = role, PromptBytes = promptBytes, FallbackModels = fallbackModels };
    }

    public static bool IsPromptVersion(string? value) =>
        value is { Length: PromptVersionLength } && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');
}
