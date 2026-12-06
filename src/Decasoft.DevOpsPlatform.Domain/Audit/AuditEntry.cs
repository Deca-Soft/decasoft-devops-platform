using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Domain.Audit;

/// <summary>A row of the append-only ledger: inserted with the fact it records, never changed or deleted (docs/17).</summary>
public sealed class AuditEntry
{
    public const int ActionMaxLength = 64;

    public const string InventoryRemovalApproved = "inventory.removal_approved";

    public const string InventoryRemovalApprovalUsed = "inventory.removal_approval_used";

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

    public static AuditEntry RemovalApproved(Guid creationKey, InventoryRemovalRefusal refusal, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return Removal(creationKey, InventoryRemovalApproved, refusal, inventoryRunId: null, occurredAtUtc);
    }

    public static AuditEntry RemovalApprovalUsed(Guid creationKey, InventoryRemovalRefusal refusal, int inventoryRunId, DateTimeOffset occurredAtUtc)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        return Removal(creationKey, InventoryRemovalApprovalUsed, refusal, inventoryRunId, occurredAtUtc);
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
}
