using System.Text.Json;
using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>The agent chat's ledger entries (docs/23 §7); apart from <see cref="AuditEntry"/>, which would pass 400 lines with them.</summary>
public static class AgentAuditEntries
{
    public const string SecretBlockedAction = "agent.secret_blocked";

    public const string LimitRefusedAction = "agent.limit_refused";

    /// <param name="where">A stable code for the text the scan refused, such as <c>user_text</c>; never the text.</param>
    /// <param name="detectorKinds">The scanner's numbers for the kinds it found, never what matched.</param>
    public static AuditEntry SecretBlocked(
        Guid creationKey, int actorUserId, int? conversationId, string where, IReadOnlyCollection<int> detectorKinds, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(detectorKinds);
        var detectors = JsonSerializer.Serialize(new { where, detectors = detectorKinds.Distinct().Order() });
        return Entry(creationKey, SecretBlockedAction, actorUserId, conversationId, where, detectors, occurredAtUtc);
    }

    /// <param name="limit">Which limit, a stable code such as <c>user_messages</c>.</param>
    public static AuditEntry LimitRefused(Guid creationKey, int actorUserId, int? conversationId, string limit, DateTimeOffset occurredAtUtc) =>
        Entry(creationKey, LimitRefusedAction, actorUserId, conversationId, limit, changeJson: null, occurredAtUtc);

    private static AuditEntry Entry(
        Guid creationKey, string action, int actorUserId, int? conversationId, string outcomeCode, string? changeJson, DateTimeOffset occurredAtUtc)
    {
        if (creationKey == Guid.Empty || actorUserId < 1 || conversationId < 1 || !IsCode(outcomeCode))
        {
            throw new DomainException("audit.agent_entry_invalid", DomainErrorKind.Validation, "An agent audit entry needs its key, its actor and a stable code.");
        }

        return AuditEntry.Agent(creationKey, action, actorUserId, conversationId, agentTurnId: null, outcomeCode, changeJson, occurredAtUtc);
    }

    // The ledger's CK_AuditEntries_OutcomeCode: [a-z0-9._] only.
    private static bool IsCode(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= AuditEntry.OutcomeCodeMaxLength && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_');
}
