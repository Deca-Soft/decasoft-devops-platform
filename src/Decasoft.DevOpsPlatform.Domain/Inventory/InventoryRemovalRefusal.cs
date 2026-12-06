using Decasoft.DevOpsPlatform.Domain.Common;

namespace Decasoft.DevOpsPlatform.Domain.Inventory;

public enum InventoryRemovalGuard
{
    GroupScan = 1,
    UnconfiguredGroups = 2,
}

public enum InventoryRemovalRefusalStatus
{
    Refused = 1,
    Approved = 2,
    Used = 3,
    Expired = 4,

    /// <summary>The guard let the next removal through on its own.</summary>
    Cleared = 5,
}

/// <summary>
/// The latest refusal of one guard target (a resource group, or the unconfigured groups), and an Admin's approval of it.
/// The approval covers exactly the counts refused; the job uses it once, in the next run, or it expires.
/// </summary>
public sealed class InventoryRemovalRefusal
{
    public const string VersionConflictCode = "inventory.removal_refusal_version_conflict";

    public const string NotRefusedCode = "inventory.removal_refusal_not_refused";

    public static readonly TimeSpan ApprovalLifetime = TimeSpan.FromHours(24);

    private InventoryRemovalRefusal()
    {
    }

    public int Id { get; private set; }

    public Guid CreationKey { get; private set; }

    public InventoryRemovalGuard Guard { get; private set; }

    /// <summary>Null for <see cref="InventoryRemovalGuard.UnconfiguredGroups"/>.</summary>
    public Guid? SubscriptionId { get; private set; }

    /// <summary>Null for <see cref="InventoryRemovalGuard.UnconfiguredGroups"/>.</summary>
    public string? ResourceGroup { get; private set; }

    /// <summary>The rows the guard counted: the group's, or the whole inventory's.</summary>
    public int Total { get; private set; }

    /// <summary>The rows the refused removal would have deleted.</summary>
    public int Removing { get; private set; }

    public InventoryRemovalRefusalStatus Status { get; private set; }

    public DateTimeOffset RefusedAtUtc { get; private set; }

    public int? RefusedInRunId { get; private set; }

    public int? ApprovedByUserId { get; private set; }

    /// <summary>Created by the page before the approval is sent, so a retried approval finds the one it already wrote.</summary>
    public Guid? ApprovalKey { get; private set; }

    public DateTimeOffset? ApprovedAtUtc { get; private set; }

    public DateTimeOffset? ApprovalExpiresAtUtc { get; private set; }

    /// <summary>The newest run when the approval was given (0 when none): only that run, or the first one after it, may use it.</summary>
    public int? LatestRunIdAtApproval { get; private set; }

    public DateTimeOffset? ClosedAtUtc { get; private set; }

    public int? UsedInRunId { get; private set; }

    public int Version { get; private set; }

    public static InventoryRemovalRefusal ForGroupScan(
        Guid creationKey, Guid subscriptionId, string resourceGroup, int total, int removing, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        if (subscriptionId == Guid.Empty || string.IsNullOrWhiteSpace(resourceGroup) || resourceGroup.Length > InventoryItem.ResourceGroupMaxLength)
        {
            throw new DomainException("inventory.scope_invalid", DomainErrorKind.Validation, "A refused removal of a resource group needs a subscription and a resource group.");
        }

        return Create(creationKey, InventoryRemovalGuard.GroupScan, subscriptionId, resourceGroup, total, removing, inventoryRunId, refusedAtUtc);
    }

    public static InventoryRemovalRefusal ForUnconfiguredGroups(Guid creationKey, int total, int removing, int? inventoryRunId, DateTimeOffset refusedAtUtc) =>
        Create(creationKey, InventoryRemovalGuard.UnconfiguredGroups, subscriptionId: null, resourceGroup: null, total, removing, inventoryRunId, refusedAtUtc);

    private static InventoryRemovalRefusal Create(
        Guid creationKey, InventoryRemovalGuard guard, Guid? subscriptionId, string? resourceGroup, int total, int removing, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        if (creationKey == Guid.Empty)
        {
            throw new DomainException("inventory.removal_refusal_key_required", DomainErrorKind.Validation, "A refused removal needs a creation key.");
        }

        var refusal = new InventoryRemovalRefusal
        {
            CreationKey = creationKey,
            Guard = guard,
            SubscriptionId = subscriptionId,
            ResourceGroup = resourceGroup,
        };
        refusal.SetRefused(total, removing, inventoryRunId, refusedAtUtc);
        return refusal;
    }

    /// <summary>
    /// The guard refused again. The same counts still waiting for an Admin change nothing, so an Admin looking at them
    /// can still approve; anything else is refused anew and any approval is dropped.
    /// </summary>
    public void Refuse(int total, int removing, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        if (Status == InventoryRemovalRefusalStatus.Refused && Total == total && Removing == removing)
        {
            return;
        }

        SetRefused(total, removing, inventoryRunId, refusedAtUtc);
        Version++;
    }

    private void SetRefused(int total, int removing, int? inventoryRunId, DateTimeOffset refusedAtUtc)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentOutOfRangeException.ThrowIfNegative(removing);
        Total = total;
        Removing = removing;
        Status = InventoryRemovalRefusalStatus.Refused;
        RefusedAtUtc = refusedAtUtc.ToUniversalTime();
        RefusedInRunId = inventoryRunId;
        ApprovedByUserId = null;
        ApprovalKey = null;
        ApprovedAtUtc = null;
        ApprovalExpiresAtUtc = null;
        LatestRunIdAtApproval = null;
        ClosedAtUtc = null;
        UsedInRunId = null;
    }

    public void Approve(int expectedVersion, int approvedByUserId, Guid approvalKey, int latestRunId, DateTimeOffset approvedAtUtc)
    {
        if (expectedVersion != Version)
        {
            throw new DomainException(VersionConflictCode, DomainErrorKind.Conflict, "The refused removal changed after it was read.");
        }

        var at = approvedAtUtc.ToUniversalTime();
        var lapsed = Status == InventoryRemovalRefusalStatus.Approved && at >= ApprovalExpiresAtUtc;
        if (Status != InventoryRemovalRefusalStatus.Refused && !lapsed)
        {
            throw new DomainException(NotRefusedCode, DomainErrorKind.Conflict, "Only a refused removal can be approved.");
        }

        if (approvalKey == Guid.Empty)
        {
            throw new DomainException("inventory.removal_approval_key_required", DomainErrorKind.Validation, "An approval needs a key.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(latestRunId);
        Status = InventoryRemovalRefusalStatus.Approved;
        ApprovedByUserId = approvedByUserId;
        ApprovalKey = approvalKey;
        ApprovedAtUtc = at;
        ApprovalExpiresAtUtc = at + ApprovalLifetime;
        LatestRunIdAtApproval = latestRunId;
        Version++;
    }

    /// <summary>Whether the approval covers these counts now; which run may use it is the caller's check.</summary>
    public bool Approves(int total, int removing, DateTimeOffset nowUtc) =>
        Status == InventoryRemovalRefusalStatus.Approved && Total == total && Removing == removing && nowUtc < ApprovalExpiresAtUtc;

    public void Use(int total, int removing, int inventoryRunId, DateTimeOffset usedAtUtc)
    {
        if (!Approves(total, removing, usedAtUtc))
        {
            throw new DomainException("inventory.removal_not_approved", DomainErrorKind.Rule, "No valid approval covers this removal.");
        }

        Status = InventoryRemovalRefusalStatus.Used;
        UsedInRunId = inventoryRunId;
        ClosedAtUtc = usedAtUtc.ToUniversalTime();
        Version++;
    }

    /// <summary>The guard passed without it: a waiting refusal is cleared, an unused approval expires.</summary>
    public void Close(DateTimeOffset closedAtUtc)
    {
        if (Status == InventoryRemovalRefusalStatus.Approved)
        {
            Expire(closedAtUtc);
        }
        else if (Status == InventoryRemovalRefusalStatus.Refused)
        {
            Status = InventoryRemovalRefusalStatus.Cleared;
            ClosedAtUtc = closedAtUtc.ToUniversalTime();
            Version++;
        }
    }

    /// <summary>An approval the next run did not use is gone; nothing else changes.</summary>
    public void Expire(DateTimeOffset expiredAtUtc)
    {
        if (Status != InventoryRemovalRefusalStatus.Approved)
        {
            return;
        }

        Status = InventoryRemovalRefusalStatus.Expired;
        ClosedAtUtc = expiredAtUtc.ToUniversalTime();
        Version++;
    }
}
