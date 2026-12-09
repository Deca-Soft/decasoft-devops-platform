using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Reviews;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>The agent chat's ledger entries (docs/23 §7); apart from <see cref="AuditEntry"/>, which would pass 400 lines with them.</summary>
public static class AgentAuditEntries
{
    public const string SecretBlockedAction = "agent.secret_blocked";

    public const string LimitRefusedAction = "agent.limit_refused";

    public const string ModelRefusedAction = "agent.model_refused";

    public const string AppendRefusedAction = "agent.append_refused";

    public const string ToolCallStartedAction = "agent.tool_call.started";
    public const string ToolCallDeniedAction = "agent.tool_call.denied";
    public const string ToolCallCompletedAction = "agent.tool_call.completed";
    public const string ToolCallFailedAction = "agent.tool_call.failed";

    public const string TargetConfirmedAction = "agent.target_confirmed";

    public const string SubmitCheckAction = "agent.submit_check";
    public const string ApprovalReviewAction = "agent.approval_review";
    public const string SubmitCheckStartedCode = "started";
    public const string SubmitCheckAnsweredAction = "agent.submit_check.answered";
    public const string SubmitCheckInformationalAckAction = "agent.submit_check.informational_ack";
    public const string SubmitCheckUnavailableSubmitAction = "agent.submit_check.unavailable_submit";

    private static readonly HashSet<string> ToolCallActions = new(StringComparer.Ordinal) { ToolCallStartedAction, ToolCallDeniedAction, ToolCallCompletedAction, ToolCallFailedAction };

    /// <summary>The category a refusal records when the API's is missing or not a stable code.</summary>
    public const string OtherCategory = "other";

    /// <param name="where">A stable code for the text the scan refused, such as <c>user_text</c>; never the text.</param>
    /// <param name="detectorKinds">The scanner's numbers for the kinds it found, never what matched.</param>
    public static AuditEntry SecretBlocked(
        Guid creationKey, int actorUserId, int? conversationId, string where, IReadOnlyCollection<int> detectorKinds, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(detectorKinds);
        var detectors = JsonSerializer.Serialize(new { where, detectors = detectorKinds.Distinct().Order() });
        return Entry(creationKey, SecretBlockedAction, actorUserId, conversationId, where, detectors, occurredAtUtc);
    }

    /// <summary>The person confirmed a draft's target (docs/23 §4.2): the draft version and the resource ref, never its name.</summary>
    public static AuditEntry TargetConfirmed(Guid creationKey, int actorUserId, int conversationId, int draftVersion, int resourceRef, DateTimeOffset occurredAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(conversationId);
        return Entry(creationKey, TargetConfirmedAction, actorUserId, conversationId, "ok", JsonSerializer.Serialize(new { draftVersion, resourceRef }), occurredAtUtc);
    }

    /// <param name="limit">Which limit, a stable code such as <c>user_messages</c>.</param>
    public static AuditEntry LimitRefused(Guid creationKey, int actorUserId, int? conversationId, string limit, DateTimeOffset occurredAtUtc) =>
        Entry(creationKey, LimitRefusedAction, actorUserId, conversationId, limit, changeJson: null, occurredAtUtc);

    /// <param name="reason">What was refused, a stable code such as <c>block_type</c>; never the content.</param>
    public static AuditEntry AppendRefused(Guid creationKey, int actorUserId, int conversationId, int agentTurnId, string reason, DateTimeOffset occurredAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(conversationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(agentTurnId);
        return Entry(creationKey, AppendRefusedAction, actorUserId, conversationId, reason, changeJson: null, occurredAtUtc, agentTurnId);
    }

    /// <summary>A tool call's entry (docs/23 §4.1 steps 2, 7 and 10): started, denied, completed or failed.</summary>
    /// <param name="outcomeCode">A stable code: why it was denied or failed, or <c>ok</c>.</param>
    public static AuditEntry ToolCall(
        Guid creationKey, string action, int actorUserId, int conversationId, int agentTurnId, AgentToolCallKey toolCall, string outcomeCode, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(toolCall);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(conversationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(agentTurnId);
        if (!ToolCallActions.Contains(action) || toolCall.TurnAttempt < 1 || !Conversations.ToolIdentifiers.IsToolUseId(toolCall.ToolUseId)
            || (toolCall.ToolName is not null && !Conversations.ToolIdentifiers.IsToolName(toolCall.ToolName))
            || toolCall.ArgumentsSha256 is { Length: not AuditEntry.Sha256Length } || toolCall.ResultSha256 is { Length: not AuditEntry.Sha256Length })
        {
            throw new DomainException("audit.agent_entry_invalid", DomainErrorKind.Validation, "A tool call's entry needs its key, the API's ids and SHA-256 hashes of 32 bytes.");
        }

        if (creationKey == Guid.Empty || actorUserId < 1 || !IsCode(outcomeCode))
        {
            throw new DomainException("audit.agent_entry_invalid", DomainErrorKind.Validation, "An agent audit entry needs its key, its actor and a stable code.");
        }

        return AuditEntry.Agent(creationKey, action, actorUserId, conversationId, agentTurnId, outcomeCode, changeJson: null, occurredAtUtc, toolCall);
    }

    /// <param name="category">The API's <c>stop_details.category</c> when it is a stable code; <see cref="OtherCategory"/> otherwise.</param>
    /// <param name="counted">Whether the refusal counts toward closing the conversation (docs/23 §12).</param>
    public static AuditEntry ModelRefused(Guid creationKey, int actorUserId, int conversationId, int agentTurnId, string? category, bool counted, DateTimeOffset occurredAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(conversationId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(agentTurnId);
        var code = IsCode(category) ? category! : OtherCategory;
        return Entry(creationKey, ModelRefusedAction, actorUserId, conversationId, code, JsonSerializer.Serialize(new { counted }), occurredAtUtc, agentTurnId);
    }

    /// <summary>The requester answered a must-answer finding, or Submit stored an earlier chain's answer for it (docs/23 §7).</summary>
    /// <param name="reasonSha256">The reason's hash, never its text; null for <b>Yes, production</b>.</param>
    public static AuditEntry SubmitCheckAnswered(
        Guid creationKey, int actorUserId, SubmitCheckSubject subject, int findingId, string kind, byte[]? reasonSha256, int? carriedFromAnswerId, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(findingId);
        var change = JsonSerializer.Serialize(new
        {
            changeRequestId = subject.ChangeRequestId,
            draftVersion = subject.RequestVersion,
            chainId = subject.ChainId,
            findingId,
            reasonSha256 = reasonSha256 is null ? null : Convert.ToHexStringLower(reasonSha256),
            carriedFromAnswerId,
        });
        return Entry(creationKey, SubmitCheckAnsweredAction, actorUserId, conversationId: null, kind, change, occurredAtUtc, review: new(subject.ChainId, null, findingId, null, null));
    }

    /// <summary>
    /// A review step's entry (docs/23 §7): <c>agent.submit_check</c> on the requester side, <c>agent.approval_review</c> on the
    /// approver's; with <paramref name="end"/> null it is written before the step, otherwise with the step's outcome.
    /// </summary>
    public static AuditEntry ReviewStep(
        Guid creationKey, int actorUserId, ReviewSide side, SubmitCheckSubject subject, int conversationId, ReviewStepEntry step, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(conversationId);
        if (step.Step is < 0 or > ReviewChainRules.LastStep || step.InputSha256 is { Length: not AuditEntry.Sha256Length })
        {
            throw new DomainException("audit.agent_entry_invalid", DomainErrorKind.Validation, "A review step's entry needs its step and a SHA-256 input hash of 32 bytes.");
        }

        var change = JsonSerializer.Serialize(new
        {
            changeRequestId = subject.ChangeRequestId,
            requestVersion = subject.RequestVersion,
            inputSha256 = step.InputSha256 is null ? null : Convert.ToHexStringLower(step.InputSha256),
            findingCount = step.End is null ? (int?)null : step.FindingCount,
            refusedFindingCount = step.End is null ? (int?)null : step.RefusedFindingCount,
        });
        return Entry(
            creationKey,
            side == ReviewSide.Approver ? ApprovalReviewAction : SubmitCheckAction,
            actorUserId,
            conversationId,
            step.End is null ? SubmitCheckStartedCode : step.End.ReasonCode ?? "ok",
            change,
            occurredAtUtc,
            step.AgentTurnId,
            new AgentReviewColumns(subject.ChainId, (byte)step.Step, null, step.End?.Outcome, step.PromptVersion));
    }

    public static AuditEntry SubmitCheckInformationalAck(Guid creationKey, int actorUserId, SubmitCheckSubject subject, int count, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var change = JsonSerializer.Serialize(new { changeRequestId = subject.ChangeRequestId, draftVersion = subject.RequestVersion, chainId = subject.ChainId, count });
        return Entry(creationKey, SubmitCheckInformationalAckAction, actorUserId, conversationId: null, "ok", change, occurredAtUtc, review: new(subject.ChainId, null, null, null, null));
    }

    /// <param name="steps">The reviewer steps that did not run, each with its outcome and reason code.</param>
    public static AuditEntry SubmitCheckUnavailableSubmit(Guid creationKey, int actorUserId, SubmitCheckSubject subject, IReadOnlyList<StepEnd> steps, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(steps);
        var change = JsonSerializer.Serialize(new
        {
            changeRequestId = subject.ChangeRequestId,
            draftVersion = subject.RequestVersion,
            chainId = subject.ChainId,
            steps = steps.Select(s => new { step = s.Step, outcome = s.Outcome.ToString(), reason = s.ReasonCode }),
        });
        return Entry(creationKey, SubmitCheckUnavailableSubmitAction, actorUserId, conversationId: null, "ok", change, occurredAtUtc, review: new(subject.ChainId, null, null, null, null));
    }

    private static AuditEntry Entry(
        Guid creationKey, string action, int actorUserId, int? conversationId, string outcomeCode, string? changeJson, DateTimeOffset occurredAtUtc, int? agentTurnId = null,
        AgentReviewColumns? review = null)
    {
        if (creationKey == Guid.Empty || actorUserId < 1 || conversationId < 1 || !IsCode(outcomeCode))
        {
            throw new DomainException("audit.agent_entry_invalid", DomainErrorKind.Validation, "An agent audit entry needs its key, its actor and a stable code.");
        }

        return AuditEntry.Agent(creationKey, action, actorUserId, conversationId, agentTurnId, outcomeCode, changeJson, occurredAtUtc, review: review);
    }

    // The ledger's CK_AuditEntries_OutcomeCode: [a-z0-9._] only.
    private static bool IsCode(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= AuditEntry.OutcomeCodeMaxLength && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_');
}

/// <summary>The checked version a submit-check entry names; the request's own columns stay empty so its history lists only request actions.</summary>
public sealed record SubmitCheckSubject(int ChangeRequestId, int RequestVersion, int ChainId);

/// <summary>The tool call a ledger entry names (docs/23 §7): its natural key, the conversation's <c>tool_use.id</c> per turn attempt.</summary>
public sealed record AgentToolCallKey(byte TurnAttempt, string ToolUseId, string? ToolName, byte[]? ArgumentsSha256, byte[]? ResultSha256);

/// <summary>The review columns of a ledger entry (docs/23 §7).</summary>
public sealed record AgentReviewColumns(int ChainId, byte? Step, int? FindingId, ReviewStepOutcome? Outcome, string? PromptVersion);

/// <param name="End">Null on the entry written before the step; the step's outcome on the one after.</param>
public sealed record ReviewStepEntry(int Step, int? AgentTurnId, byte[]? InputSha256, string? PromptVersion, StepEnd? End, int FindingCount, int RefusedFindingCount);
