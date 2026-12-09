using System.Buffers.Binary;
using System.Security.Cryptography;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Previews;
using Decasoft.DevOpsPlatform.Domain.Requests;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>A row of the append-only ledger: inserted with the fact it records, never changed or deleted (docs/17).</summary>
public sealed class AuditEntry
{
    public const int ActionMaxLength = 64;

    public const int ToolUseIdMaxLength = 64;

    public const int ToolNameMaxLength = 96;

    public const int OutcomeCodeMaxLength = 64;

    public const int Sha256Length = 32;

    public const string InventoryRemovalApproved = "inventory.removal_approved";

    public const string InventoryRemovalApprovalUsed = "inventory.removal_approval_used";

    public const string ProjectCreated = "project.created";

    public const string ProjectRenamed = "project.renamed";

    public const string ProjectDeleted = "project.deleted";

    public const string EnvironmentAdded = "project.environment_added";

    public const string EnvironmentChanged = "project.environment_changed";

    public const string EnvironmentRemoved = "project.environment_removed";

    public const string MemberAdded = "project.member_added";

    public const string MemberRemoved = "project.member_removed";

    public const string ChangeRequestCreated = "change_request.created";

    public const string ChangeRequestVersionAdded = "change_request.version_added";

    public const string ChangeRequestSubmitted = "change_request.submitted";

    public const string ChangeRequestApproved = "change_request.approved";

    public const string ChangeRequestRejected = "change_request.rejected";

    public const string ChangeRequestCancelled = "change_request.cancelled";

    public const string ChangeRequestMarkedRun = "change_request.marked_run";

    public const string ChangeRequestVerified = "change_request.verified";

    public const string ChangeRequestFailed = "change_request.failed";

    public const string ChangeRequestVerificationQueued = "change_request.verification_queued";

    public const string ChangeRequestRetried = "change_request.retried";

    public const string ChangeRequestPreviewQueued = "change_request.preview_queued";

    public const string ChangeRequestScriptDownloaded = "change_request.script_downloaded";

    /// <summary>Written before the platform deploys an approved version (DOP-170): the audit comes before the act.</summary>
    public const string ChangeRequestRunStarted = "change_request.run_started";

    /// <summary>What the platform's deployment answered, in <see cref="OutcomeCode"/>; the verification after it decides the status.</summary>
    public const string ChangeRequestRunFinished = "change_request.run_finished";

    public const string SettingChanged = "settings.changed";

    public const int RequestHistoryMaxCount = 200;

    private static readonly HashSet<string> ProjectActions =
        [ProjectCreated, ProjectRenamed, ProjectDeleted, EnvironmentAdded, EnvironmentChanged, EnvironmentRemoved, MemberAdded, MemberRemoved];

    private static readonly HashSet<string> ChangeRequestActions =
        [ChangeRequestCreated, ChangeRequestVersionAdded, ChangeRequestSubmitted, ChangeRequestApproved, ChangeRequestRejected, ChangeRequestCancelled, ChangeRequestMarkedRun, ChangeRequestVerified, ChangeRequestFailed, ChangeRequestVerificationQueued, ChangeRequestRetried, ChangeRequestPreviewQueued, ChangeRequestScriptDownloaded, ChangeRequestRunStarted, ChangeRequestRunFinished];

    private AuditEntry()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public string Action { get; private set; } = string.Empty;

    /// <summary>The person the entry is about: the Admin who approved, also on the entry of the job's use of that approval.</summary>
    public int? ActorUserId { get; private set; }

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public int? InventoryRemovalRefusalId { get; private set; }

    public InventoryRemovalGuard? RemovalGuard { get; private set; }

    public Guid? SubscriptionId { get; private set; }

    public string? ResourceGroup { get; private set; }

    public int? Total { get; private set; }

    public int? Removing { get; private set; }

    public byte[]? RemovalHash { get; private set; }

    public string? RemovedGroups { get; private set; }

    public int? InventoryRunId { get; private set; }

    public AuditSubject? Subject { get; private set; }

    public int? SubjectId { get; private set; }

    /// <summary>
    /// As JSON: a project change's values before and after (for a create only after, for a delete only before); a request's
    /// rejection reason.
    /// </summary>
    public string? ChangeJson { get; private set; }

    public int? ChangeRequestId { get; private set; }

    /// <summary>The number of the request's version the entry is about; null before the request has one.</summary>
    public int? ChangeRequestVersion { get; private set; }

    public string? BundleHash { get; private set; }

    public int? PreviewRunId { get; private set; }

    public int? ConversationId { get; private set; }

    public int? AgentTurnId { get; private set; }

    public byte? AgentTurnAttempt { get; private set; }

    /// <summary>The API's <c>tool_use.id</c>: with the conversation, the action and the turn attempt, the natural key of a tool-call entry.</summary>
    public string? ToolUseId { get; private set; }

    public string? ToolName { get; private set; }

    public byte[]? ArgumentsSha256 { get; private set; }

    public byte[]? ResultSha256 { get; private set; }

    public string? OutcomeCode { get; private set; }

    public string? ReviewerPromptVersion { get; private set; }

    public int? ReviewChainId { get; private set; }

    public byte? ReviewStep { get; private set; }

    public int? ReviewFindingId { get; private set; }

    public string? ReviewOutcome { get; private set; }

    public static AuditEntry RequestCreated(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestCreated, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestVersionAdded(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestVersionAdded, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestSubmitted(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestSubmitted, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestCancelled(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestCancelled, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestMarkedRun(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestMarkedRun, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestRunStarted(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestRunStarted, actorUserId, request, occurredAtUtc);

    /// <param name="outcomeCode">A stable code: the deployment's own answer, never Azure's message text.</param>
    public static AuditEntry RequestRunFinished(Guid creationKey, int actorUserId, ChangeRequest request, string outcomeCode, DateTimeOffset occurredAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outcomeCode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(outcomeCode.Length, OutcomeCodeMaxLength);
        var entry = Request(creationKey, ChangeRequestRunFinished, actorUserId, request, occurredAtUtc);
        entry.OutcomeCode = outcomeCode;
        return entry;
    }

    public static AuditEntry RequestVerified(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestVerified, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestFailed(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestFailed, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestVerificationQueued(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestVerificationQueued, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestRetried(Guid creationKey, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc) =>
        Request(creationKey, ChangeRequestRetried, actorUserId, request, occurredAtUtc);

    public static AuditEntry RequestApproved(Guid creationKey, ChangeRequestDecision decision, DateTimeOffset occurredAtUtc) =>
        Decision(creationKey, ChangeRequestApproved, ChangeRequestOutcome.Approved, decision, occurredAtUtc);

    /// <param name="reasonJson">The approver's reason as a JSON document: the decisions ledger has no column for it.</param>
    public static AuditEntry RequestRejected(Guid creationKey, ChangeRequestDecision decision, string reasonJson, DateTimeOffset occurredAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonJson);
        var entry = Decision(creationKey, ChangeRequestRejected, ChangeRequestOutcome.Rejected, decision, occurredAtUtc);
        entry.ChangeJson = reasonJson;
        return entry;
    }

    /// <summary>Written before the scripts of <paramref name="versionNumber"/> leave the platform.</summary>
    public static AuditEntry ScriptDownloaded(Guid creationKey, int actorUserId, int changeRequestId, int versionNumber, string bundleHash, DateTimeOffset occurredAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(bundleHash);
        return ChangeRequestEntry(creationKey, ChangeRequestScriptDownloaded, actorUserId, changeRequestId, versionNumber, bundleHash, occurredAtUtc);
    }

    /// <param name="run">The saved run: the entry names its id, its request version and its bundle hash.</param>
    public static AuditEntry PreviewQueued(Guid creationKey, PreviewRun run, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(run.Id);
        var entry = ChangeRequestEntry(creationKey, ChangeRequestPreviewQueued, run.RequestedByUserId, run.ChangeRequestId, run.VersionNumber, run.BundleHash, occurredAtUtc);
        entry.PreviewRunId = run.Id;
        return entry;
    }

    /// <param name="creationKey">The command's own key: a retried command finds the entry its first attempt wrote.</param>
    public static AuditEntry ProjectChange(Guid creationKey, string action, int actorUserId, AuditSubject subject, int subjectId, string changeJson, DateTimeOffset occurredAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("audit.creation_key_required", DomainErrorKind.Validation, "An audit entry needs a creation key.");
        }

        if (!ProjectActions.Contains(action))
        {
            throw new ArgumentException("Not a project audit action.", nameof(action));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(subjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(changeJson);
        return new AuditEntry
        {
            CreationKey = creationKey,
            Action = action,
            ActorUserId = actorUserId,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            Subject = subject,
            SubjectId = subjectId,
            ChangeJson = changeJson,
        };
    }

    /// <param name="creationKey">The command's own key: a retried command finds the entry its first attempt wrote.</param>
    /// <param name="changeJson">The setting's name, its value before and after, and the reason.</param>
    public static AuditEntry SettingChange(Guid creationKey, int actorUserId, int settingId, string changeJson, DateTimeOffset occurredAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("audit.creation_key_required", DomainErrorKind.Validation, "An audit entry needs a creation key.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settingId);
        ArgumentException.ThrowIfNullOrWhiteSpace(changeJson);
        return new AuditEntry
        {
            CreationKey = creationKey,
            Action = SettingChanged,
            ActorUserId = actorUserId,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            Subject = AuditSubject.Setting,
            SubjectId = settingId,
            ChangeJson = changeJson,
        };
    }

    public static AuditEntry RemovalApproved(Guid creationKey, InventoryRemovalRefusal refusal, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return Removal(creationKey, InventoryRemovalApproved, refusal, inventoryRunId: null, occurredAtUtc);
    }

    /// <summary>Keyed by the approval and the run, so the unique key index refuses a second use row for the same run.</summary>
    public static AuditEntry RemovalApprovalUsed(InventoryRemovalRefusal refusal, int inventoryRunId, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        if (refusal.ApprovalKey is not { } approvalKey)
        {
            throw new DomainException("audit.removal_not_approved", DomainErrorKind.Rule, "Only an approved removal is audited.");
        }

        return Removal(ApprovalUseKey(approvalKey, inventoryRunId), InventoryRemovalApprovalUsed, refusal, inventoryRunId, occurredAtUtc);
    }

    /// <summary>An agent chat entry; <see cref="AgentAuditEntries"/> checks its values first.</summary>
    internal static AuditEntry Agent(
        Guid creationKey, string action, int actorUserId, int? conversationId, int? agentTurnId, string? outcomeCode, string? changeJson, DateTimeOffset occurredAtUtc,
        AgentToolCallKey? toolCall = null, AgentReviewColumns? review = null) =>
        new()
        {
            CreationKey = creationKey,
            Action = action,
            ActorUserId = actorUserId,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            ConversationId = conversationId,
            AgentTurnId = agentTurnId,
            OutcomeCode = outcomeCode,
            ChangeJson = changeJson,
            AgentTurnAttempt = toolCall?.TurnAttempt,
            ToolUseId = toolCall?.ToolUseId,
            ToolName = toolCall?.ToolName,
            ArgumentsSha256 = toolCall?.ArgumentsSha256,
            ResultSha256 = toolCall?.ResultSha256,
            ReviewChainId = review?.ChainId,
            ReviewStep = review?.Step,
            ReviewFindingId = review?.FindingId,
            ReviewOutcome = review?.Outcome?.ToString(),
            ReviewerPromptVersion = review?.PromptVersion,
        };

    private static Guid ApprovalUseKey(Guid approvalKey, int inventoryRunId)
    {
        Span<byte> input = stackalloc byte[20];
        approvalKey.TryWriteBytes(input);
        BinaryPrimitives.WriteInt32LittleEndian(input[16..], inventoryRunId);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private static AuditEntry Removal(Guid creationKey, string action, InventoryRemovalRefusal refusal, int? inventoryRunId, DateTimeOffset occurredAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("audit.creation_key_required", DomainErrorKind.Validation, "An audit entry needs a creation key.");
        }

        if (refusal.ApprovedByUserId is not { } approvedBy)
        {
            throw new DomainException("audit.removal_not_approved", DomainErrorKind.Rule, "Only an approved removal is audited.");
        }

        return new AuditEntry
        {
            CreationKey = creationKey,
            Action = action,
            ActorUserId = approvedBy,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            InventoryRemovalRefusalId = refusal.Id,
            RemovalGuard = refusal.Guard,
            SubscriptionId = refusal.SubscriptionId,
            ResourceGroup = refusal.ResourceGroup,
            Total = refusal.Total,
            Removing = refusal.Removing,
            RemovalHash = refusal.RemovalHash,
            RemovedGroups = refusal.RemovedGroups,
            InventoryRunId = inventoryRunId,
        };
    }

    private static AuditEntry Request(Guid creationKey, string action, int actorUserId, ChangeRequest request, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ChangeRequestEntry(creationKey, action, actorUserId, request.Id, request.VersionCount == 0 ? null : request.VersionCount, request.LatestBundleHash, occurredAtUtc);
    }

    private static AuditEntry Decision(Guid creationKey, string action, ChangeRequestOutcome outcome, ChangeRequestDecision decision, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        if (decision.Outcome != outcome)
        {
            throw new ArgumentException($"Not a decision with the outcome {outcome}.", nameof(decision));
        }

        return ChangeRequestEntry(creationKey, action, decision.ApproverUserId, decision.ChangeRequestId, decision.VersionNumber, decision.BundleHash, occurredAtUtc);
    }

    private static AuditEntry ChangeRequestEntry(Guid creationKey, string action, int actorUserId, int changeRequestId, int? version, string? bundleHash, DateTimeOffset occurredAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("audit.creation_key_required", DomainErrorKind.Validation, "An audit entry needs a creation key.");
        }

        if (!ChangeRequestActions.Contains(action))
        {
            throw new ArgumentException("Not a change request audit action.", nameof(action));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(actorUserId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(changeRequestId);
        return new AuditEntry
        {
            CreationKey = creationKey,
            Action = action,
            ActorUserId = actorUserId,
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            ChangeRequestId = changeRequestId,
            ChangeRequestVersion = version,
            BundleHash = bundleHash,
        };
    }
}
