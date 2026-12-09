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
    public const int MaxTokensPerCallCeiling = 32_000;
    public const int AssistantMessageBytesCeiling = 512 * 1024;
    public const int ReviewMaxInputBytesCeiling = 200 * 1024;
    public const int ReviewMaxTokensCeiling = 8_000;
    public const int ReviewRecentMessagesCeiling = 40;
    public const int SubmitChecksPerConversationCeiling = 10;
    public const int ReviewChainsPerUserPerDayCeiling = 50;

    public static readonly TimeSpan MessageDeadlineCeiling = TimeSpan.FromSeconds(600);
    public static readonly TimeSpan ToolTimeoutCeiling = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ClaimWaitCeiling = TimeSpan.FromSeconds(25);
    public static readonly TimeSpan ReviewStepDeadlineCeiling = TimeSpan.FromSeconds(600);

    /// <summary>The Agents host's timeout for one tool call: a lease must outlast it, and a model call, by <see cref="LeaseMargin"/>.</summary>
    public static readonly TimeSpan ToolCallClientTimeout = TimeSpan.FromSeconds(75);

    public static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(15);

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

    /// <summary>The <c>max_tokens</c> of a model call while nothing meters it (DOP-189 lowers it near a budget).</summary>
    public int MaxTokensPerCall { get; init; } = 8_000;

    /// <summary>The UTF-8 size of an assistant <c>content</c> array <c>complete</c> accepts (docs/23 §4.1).</summary>
    public int MaxAssistantMessageBytes { get; init; } = 256 * 1024;

    /// <summary>Each model call's timeout is the smaller of this and the turn's remaining deadline (docs/23 §6.2).</summary>
    public TimeSpan ModelCallTimeout { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>
    /// Longer than a model call and a tool call, each by <see cref="LeaseMargin"/>: a stale worker's last call has ended before
    /// anyone can claim its turn.
    /// </summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(210);

    /// <summary>The longest wait between the worker's heartbeats, which beat every 5 s when this is longer; at most a quarter of <see cref="LeaseDuration"/>.</summary>
    public TimeSpan LeaseRenewAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a claim waits for a turn before it answers that there is none.</summary>
    public TimeSpan ClaimWait { get; init; } = TimeSpan.FromSeconds(25);

    /// <summary>From a review step's enqueue to its turn's <c>DeadlineUtc</c> (docs/23 §4.4 "Every step ends with an outcome").</summary>
    public TimeSpan ReviewStepDeadline { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>A reviewer's built input, not counting its own prompt (docs/23 §4.4 "Input cap and cut order").</summary>
    public int ReviewMaxInputBytes { get; init; } = 61_440;

    /// <summary>The newest requester messages the cut order never drops.</summary>
    public int ReviewRecentMessages { get; init; } = 10;

    /// <summary>A review step's <c>max_tokens</c>, never lowered near a budget: a step that does not fit is refused (docs/23 §4.4 "Cost").</summary>
    public int ReviewMaxTokens { get; init; } = 4_000;

    /// <summary>Completed chains a conversation gets; past it a new version gets step 0 only (docs/23 §4.4 "Re-runs and the cap").</summary>
    public int MaxSubmitChecksPerConversation { get; init; } = 3;

    /// <summary>Chains a person may start per UTC day, both sides counted (docs/23 §4.4 "Limits").</summary>
    public int MaxReviewChainsPerUserPerDay { get; init; } = 10;
}
