namespace Decasoft.DevOpsPlatform.Application.Conversations;

/// <summary>
/// The chat's limits and kill switch (docs/23 §10), from app configuration section <c>Agent</c>, checked at start-up against
/// the ceilings here. The one type services read them through: DOP-188 feeds it from the platform settings later.
/// </summary>
public sealed class AgentLimits
{
    public const string SectionName = "Agent";

    public const int MessageCharactersCeiling = 16_000;
    public const int UserMessagesCeiling = 200;
    public const int ModelCallsCeiling = 20;
    public const int ToolCallsCeiling = 40;
    public const int ToolResultBytesCeiling = 64 * 1024;

    public static readonly TimeSpan MessageDeadlineCeiling = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan ToolTimeoutCeiling = TimeSpan.FromSeconds(60);

    /// <summary>Off: Send is refused and nothing is claimed.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>In UTF-16 code units, as <see cref="string.Length"/> and HTML <c>maxlength</c> count them.</summary>
    public int MaxMessageCharacters { get; init; } = 4_000;

    /// <summary>Messages a person types into one conversation; notices and tool results don't count.</summary>
    public int MaxUserMessages { get; init; } = 40;

    public int MaxModelCallsPerMessage { get; init; } = 8;

    public int MaxToolCallsPerMessage { get; init; } = 16;

    /// <summary>From Send to the turn's <c>DeadlineUtc</c>.</summary>
    public TimeSpan MessageDeadline { get; init; } = TimeSpan.FromSeconds(300);

    public TimeSpan ToolTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public int MaxToolResultBytes { get; init; } = 24 * 1024;
}
